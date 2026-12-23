package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.Delivery;
import com.elementmarket.wallet.application.WalletCommand;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.Symbol;
import org.springframework.stereotype.Component;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.util.Optional;
import java.util.UUID;

/**
 * Anti-corruption layer towards the publishers: turns an integration event of order-service or identity-service
 * into a {@link WalletCommand}, so their field names and quirks end here. An event of another type is empty. An
 * event of ours that cannot be read throws {@link MalformedMessageException}: it is money or an account deletion,
 * and must end up where somebody sees it instead of disappearing.
 */
@Component
public class WalletMessageTranslator {

    private final ObjectMapper mapper;

    public WalletMessageTranslator(ObjectMapper mapper) {
        this.mapper = mapper;
    }

    public Optional<WalletCommand> translate(byte[] body) {
        try {
            String eventType = MassTransitMessage.typeOf(body, mapper);
            if (eventType == null) {
                throw new MalformedMessageException("the envelope names no message type");
            }
            JsonNode event = MassTransitMessage.messageOf(body, mapper);
            return switch (eventType) {
                case "PaymentRequestedEvent" -> Optional.of(charge(delivery(body, eventType, event), event));
                case "PaymentRefundRequestedEvent" -> Optional.of(refund(delivery(body, eventType, event), event));
                case "AssetsCreditedEvent" -> Optional.of(credit(delivery(body, eventType, event), event));
                case "UserDeletedEvent" -> Optional.of(new EraseAccount(id(event, "userId", "UserId")));
                default -> Optional.empty();
            };
        } catch (JacksonException | IllegalArgumentException e) {
            // Broken JSON, or a value that is not an id, a symbol, an amount or a weight.
            throw new MalformedMessageException("unreadable wallet event: " + e.getMessage(), e);
        }
    }

    private static ChargeOrder charge(Delivery delivery, JsonNode event) {
        BigDecimal amount = MassTransitMessage.decimal(event, "amount", "Amount");
        return new ChargeOrder(
                delivery,
                customer(event),
                // A missing or negative amount is still a request the saga waits on: zero gets it refused.
                amount.signum() > 0 ? Money.of(amount) : Money.ZERO,
                symbolOrNull(event),
                grams(event));
    }

    private static RefundOrder refund(Delivery delivery, JsonNode event) {
        return new RefundOrder(delivery, customer(event), symbolOrNull(event), grams(event));
    }

    private static CreditAssets credit(Delivery delivery, JsonNode event) {
        Grams grams = grams(event);
        BigDecimal totalPrice = MassTransitMessage.decimal(event, "totalPrice", "TotalPrice");
        if (grams.isZero() || totalPrice.signum() <= 0) {
            throw new MalformedMessageException("order " + delivery.orderId() + " was delivered without grams or price");
        }
        String slug = MassTransitMessage.text(event, "compoundSlug", "CompoundSlug");
        return new CreditAssets(
                delivery,
                customer(event),
                Symbol.of(MassTransitMessage.text(event, "elementSymbol", "ElementSymbol")),
                grams,
                Money.of(totalPrice),
                slug == null || slug.isBlank() ? Holding.ELEMENTAL : slug,
                MassTransitMessage.text(event, "productLabel", "ProductLabel"));
    }

    private Delivery delivery(byte[] body, String eventType, JsonNode event) {
        UUID orderId = id(event, "orderId", "OrderId");
        String messageId = MassTransitMessage.messageIdOf(body, mapper);
        return new Delivery(
                // Without an id of its own, a redelivery is still recognised by its type and order.
                messageId != null
                        ? UUID.fromString(messageId)
                        : UUID.nameUUIDFromBytes((eventType + ":" + orderId).getBytes(StandardCharsets.UTF_8)),
                eventType,
                orderId);
    }

    private static UUID customer(JsonNode event) {
        return id(event, "customerId", "CustomerId");
    }

    private static UUID id(JsonNode event, String camelName, String pascalName) {
        String text = MassTransitMessage.text(event, camelName, pascalName);
        if (text == null) {
            throw new MalformedMessageException("the event has no " + camelName);
        }
        return UUID.fromString(text);
    }

    private static Symbol symbolOrNull(JsonNode event) {
        String text = MassTransitMessage.text(event, "elementSymbol", "ElementSymbol");
        return text == null || text.isBlank() ? null : Symbol.of(text);
    }

    private static Grams grams(JsonNode event) {
        return Grams.of(MassTransitMessage.decimal(event, "quantity", "Quantity"));
    }
}
