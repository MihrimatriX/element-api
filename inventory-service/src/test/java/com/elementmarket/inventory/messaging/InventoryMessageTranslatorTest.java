package com.elementmarket.inventory.messaging;

import com.elementmarket.inventory.application.InventoryCommand;
import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Symbol;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.json.JsonMapper;

import java.util.Optional;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.*;

/** What the publishers send, in this service's words; and what happens to an event that cannot be read. */
class InventoryMessageTranslatorTest {

    private static final UUID MESSAGE = UUID.fromString("00000000-0000-4000-8000-000000000099");
    private static final UUID ORDER = UUID.fromString("00000000-0000-4000-8000-000000000001");
    private static final Symbol AU = Symbol.of("AU");

    private final InventoryMessageTranslator translator = new InventoryMessageTranslator(
            JsonMapper.builder().enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS).build());

    @Test
    void readsANewOrder() {
        ReserveStock reserve = translate(ReserveStock.class, "OrderSubmittedEvent",
                "{\"orderId\":\"%s\",\"elementSymbol\":\"au\",\"quantity\":1.5}".formatted(ORDER));
        assertEquals(MESSAGE, reserve.delivery().messageId());
        assertEquals("OrderSubmittedEvent", reserve.delivery().eventType());
        assertEquals(ORDER, reserve.delivery().orderId());
        assertEquals(AU, reserve.symbol());
        assertEquals(Grams.of("1.5"), reserve.quantity());
    }

    @ParameterizedTest
    @ValueSource(strings = {"\"quantity\":0", "\"quantity\":-3", "\"quantity\":null", "\"quantity\":0.00001", "\"other\":1"})
    void anOrderWithoutAUsableQuantityStillReachesTheStockSoTheSagaHearsNo(String quantity) {
        ReserveStock reserve = translate(ReserveStock.class, "OrderSubmittedEvent",
                "{\"orderId\":\"%s\",%s}".formatted(ORDER, quantity));
        assertEquals(Grams.ZERO, reserve.quantity());
        assertEquals(Symbol.UNKNOWN, reserve.symbol());
    }

    @Test
    void readsACancelledAndACompletedOrder() {
        ReleaseStock release = translate(ReleaseStock.class, "OrderStockReleaseEvent",
                "{\"OrderId\":\"%s\",\"ElementSymbol\":\"AU\",\"Quantity\":2}".formatted(ORDER));
        assertEquals(ORDER, release.delivery().orderId());
        assertEquals(AU, release.symbol());
        FulfillOrder fulfill = translate(FulfillOrder.class, "OrderCompletedEvent", "{\"orderId\":\"%s\"}".formatted(ORDER));
        assertEquals(ORDER, fulfill.delivery().orderId());
    }

    @Test
    void aDeskSaleGoesByItsMessageIdBecauseItHasNoOrder() {
        RestockSale sale = translate(RestockSale.class, "ElementSoldEvent", "{\"elementSymbol\":\"AU\",\"grams\":2.5}");
        assertEquals(MESSAGE, sale.saleId());
        assertNull(sale.delivery().orderId());
        assertEquals(Grams.of("2.5"), sale.grams());
    }

    @Test
    void aRedeliveryWithoutAMessageIdIsStillRecognised() {
        byte[] body = """
                {"messageType":["urn:message:Element.Shared.Events:OrderCompletedEvent"],"message":{"orderId":"%s"}}
                """.formatted(ORDER).getBytes();
        assertEquals(translator.translate(body), translator.translate(body));
    }

    @Test
    void anEventOfAnotherKindIsNotOurs() {
        assertEquals(Optional.empty(), translator.translate(envelope("OrderShippedEvent", "{}")));
    }

    @Test
    void anOrderWhoseQuantityIsNoNumberIsNotRefusedAsIfItAskedForNothing() {
        assertThrows(MalformedMessageException.class, () -> translator.translate(envelope("OrderSubmittedEvent",
                "{\"orderId\":\"%s\",\"elementSymbol\":\"AU\",\"quantity\":\"lots\"}".formatted(ORDER))));
    }

    @ParameterizedTest
    @ValueSource(strings = {"OrderSubmittedEvent", "OrderStockReleaseEvent", "OrderCompletedEvent"})
    void anEventThatNamesNoOrderIsNeverDropped(String eventType) {
        assertThrows(MalformedMessageException.class, () -> translator.translate(envelope(eventType,
                "{\"elementSymbol\":\"AU\",\"quantity\":2}")));
        assertThrows(MalformedMessageException.class, () -> translator.translate(envelope(eventType,
                "{\"orderId\":\"not-an-id\",\"elementSymbol\":\"AU\",\"quantity\":2}")));
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "{\"elementSymbol\":\"AU\"}", "{\"elementSymbol\":\"AU\",\"grams\":0}", "{\"elementSymbol\":\"AU\",\"grams\":-2}",
        "{\"grams\":2}"
    })
    void aSaleThatDoesNotSayWhatCameBackIsNeverBookedAsNothing(String event) {
        assertThrows(MalformedMessageException.class, () -> translator.translate(envelope("ElementSoldEvent", event)));
    }

    @Test
    void aSaleWithoutAnyIdCannotBeCountedOnce() {
        byte[] body = """
                {"messageType":["urn:message:Element.Shared.Events:ElementSoldEvent"],
                 "message":{"elementSymbol":"AU","grams":2}}
                """.getBytes();
        assertThrows(MalformedMessageException.class, () -> translator.translate(body));
    }

    @ParameterizedTest
    @ValueSource(strings = {"not json", "{}", "[]", ""})
    void bytesThatAreNoEnvelopeAreMalformed(String body) {
        assertThrows(MalformedMessageException.class, () -> translator.translate(body.getBytes()));
    }

    private <T extends InventoryCommand> T translate(Class<T> expected, String eventType, String eventJson) {
        return assertInstanceOf(expected, translator.translate(envelope(eventType, eventJson)).orElseThrow());
    }

    private static byte[] envelope(String eventType, String eventJson) {
        return """
                {"messageType":["urn:message:Element.Shared.Events:%s"],"messageId":"%s","message":%s}
                """.formatted(eventType, MESSAGE, eventJson).getBytes();
    }
}
