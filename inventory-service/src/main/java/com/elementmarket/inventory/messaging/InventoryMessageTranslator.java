package com.elementmarket.inventory.messaging;

import com.elementmarket.inventory.application.Delivery;
import com.elementmarket.inventory.application.InventoryCommand;
import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Symbol;
import org.springframework.stereotype.Component;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.util.Optional;
import java.util.UUID;

/**
 * Anti-corruption layer towards the publishers: turns an integration event of order-service or wallet-service
 * into an {@link InventoryCommand}, so their field names and quirks end here. An event of another type is empty.
 * An event of ours that cannot be read throws {@link MalformedMessageException}: it is about grams somebody
 * holds, and must end up where somebody sees it instead of disappearing.
 */
@Component
public class InventoryMessageTranslator {

    private final ObjectMapper mapper;

    public InventoryMessageTranslator(ObjectMapper mapper) {
        this.mapper = mapper;
    }

    public Optional<InventoryCommand> translate(byte[] body) {
        try {
            String eventType = MassTransitMessage.typeOf(body, mapper);
            if (eventType == null) {
                throw new MalformedMessageException("the envelope names no message type");
            }
            JsonNode event = MassTransitMessage.messageOf(body, mapper);
            return switch (eventType) {
                case "OrderSubmittedEvent" -> Optional.of(
                        new ReserveStock(ofOrder(body, eventType, event), symbolOrUnknown(event), quantity(event)));
                case "OrderStockReleaseEvent" -> Optional.of(
                        new ReleaseStock(ofOrder(body, eventType, event), symbolOrUnknown(event)));
                // Completion takes out what was really reserved, so the event's symbol and quantity are not read.
                case "OrderCompletedEvent" -> Optional.of(new FulfillOrder(ofOrder(body, eventType, event)));
                case "ElementSoldEvent" -> Optional.of(sale(body, eventType, event));
                default -> Optional.empty();
            };
        } catch (JacksonException | IllegalArgumentException e) {
            // Broken JSON, or a value that is not an id, a symbol or a weight.
            throw new MalformedMessageException("unreadable inventory event: " + e.getMessage(), e);
        }
    }

    private RestockSale sale(byte[] body, String eventType, JsonNode event) {
        // Desk sales have no order id, so the envelope's message id identifies the sale instead.
        UUID orderId = orderId(event);
        UUID messageId = messageId(body);
        UUID saleId = orderId != null ? orderId : messageId;
        Grams grams = Grams.of(MassTransitMessage.decimal(event, "grams", "Grams"));
        if (saleId == null || grams.isZero()) {
            throw new MalformedMessageException("a desk sale without an id or without grams");
        }
        return new RestockSale(
                delivery(messageId, eventType, saleId, orderId),
                saleId,
                Symbol.of(MassTransitMessage.text(event, "elementSymbol", "ElementSymbol")),
                grams);
    }

    private Delivery ofOrder(byte[] body, String eventType, JsonNode event) {
        UUID orderId = orderId(event);
        if (orderId == null) {
            throw new MalformedMessageException("the event has no orderId");
        }
        return delivery(messageId(body), eventType, orderId, orderId);
    }

    /** Without a message id of its own, a redelivery is still recognised by its type and what it is about. */
    private static Delivery delivery(UUID messageId, String eventType, UUID subject, UUID orderId) {
        UUID id = messageId != null
                ? messageId
                : UUID.nameUUIDFromBytes((eventType + ":" + subject).getBytes(StandardCharsets.UTF_8));
        return new Delivery(id, eventType, orderId);
    }

    private UUID messageId(byte[] body) {
        String text = MassTransitMessage.messageIdOf(body, mapper);
        return text == null ? null : UUID.fromString(text);
    }

    private static UUID orderId(JsonNode event) {
        String text = MassTransitMessage.text(event, "orderId", "OrderId");
        return text == null ? null : UUID.fromString(text);
    }

    private static Symbol symbolOrUnknown(JsonNode event) {
        String text = MassTransitMessage.text(event, "elementSymbol", "ElementSymbol");
        return text == null || text.isBlank() ? Symbol.UNKNOWN : Symbol.of(text);
    }

    /** A missing or negative quantity is still a request the saga waits on: zero gets it refused. */
    private static Grams quantity(JsonNode event) {
        BigDecimal quantity = MassTransitMessage.decimal(event, "quantity", "Quantity");
        return quantity.signum() > 0 ? Grams.of(quantity) : Grams.ZERO;
    }
}
