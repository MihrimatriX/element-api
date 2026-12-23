package com.elementmarket.inventory;

import com.elementmarket.inventory.messaging.MalformedMessageException;
import com.elementmarket.inventory.messaging.MassTransitMessage;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.ObjectMapper;
import tools.jackson.databind.json.JsonMapper;

import java.math.BigDecimal;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;

class MassTransitMessageTest {

    /** Same setting as spring.jackson.deserialization.use-big-decimal-for-floats in application.yml. */
    private final ObjectMapper mapper = JsonMapper.builder().enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS).build();

    @Test
    void readsOrderSubmitted() {
        byte[] body = """
                {"messageType":["urn:message:Element.Shared.Events:OrderSubmittedEvent"],
                 "message":{"OrderId":"00000000-0000-0000-0000-000000000001",
                            "ElementSymbol":"AU","Quantity":0.1}}
                """.getBytes();

        assertEquals("OrderSubmittedEvent", MassTransitMessage.typeOf(body, mapper));
        var message = MassTransitMessage.messageOf(body, mapper);
        assertEquals("AU", MassTransitMessage.text(message, "elementSymbol", "ElementSymbol"));
        assertEquals(new BigDecimal("0.1"), MassTransitMessage.decimal(message, "quantity", "Quantity"));
        assertEquals(BigDecimal.ZERO, MassTransitMessage.decimal(message, "grams", "Grams"));
        assertNull(MassTransitMessage.messageIdOf(body, mapper));
    }

    @Test
    void aNumberWrittenAsTextIsReadDigitForDigitBecauseMassTransitWritesDecimalsThatWay() {
        var message = mapper.readTree("{\"grams\":\"12.3456\"}");
        assertEquals(new BigDecimal("12.3456"), MassTransitMessage.decimal(message, "grams", "Grams"));
    }

    @ParameterizedTest
    @ValueSource(strings = {"\"12,5\"", "\"lots\"", "\"\"", "true", "{\"value\":5}", "[5]"})
    void aFieldThatHoldsNoNumberIsUnreadableAndNeverZero(String json) {
        var message = mapper.readTree("{\"grams\":" + json + "}");
        assertThrows(MalformedMessageException.class, () -> MassTransitMessage.decimal(message, "grams", "Grams"));
    }

    @Test
    void publishBodyKeepsTheOutboxRowIdAsMessageId() {
        var payload = mapper.createObjectNode().put("orderId", "00000000-0000-0000-0000-000000000002");
        UUID rowId = UUID.randomUUID();

        byte[] body = MassTransitMessage.publishBody(mapper, "StockReservedEvent", payload, rowId);

        assertEquals("StockReservedEvent", MassTransitMessage.typeOf(body, mapper));
        assertEquals(rowId.toString(), MassTransitMessage.messageIdOf(body, mapper));
        var message = MassTransitMessage.messageOf(body, mapper);
        assertEquals("00000000-0000-0000-0000-000000000002", MassTransitMessage.text(message, "orderId", "OrderId"));
        assertEquals("Element.Shared.Events:StockReservedEvent", MassTransitMessage.exchange("StockReservedEvent"));
    }
}
