package com.elementmarket.wallet;

import com.elementmarket.wallet.messaging.MalformedMessageException;
import com.elementmarket.wallet.messaging.MassTransitMessage;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import tools.jackson.databind.ObjectMapper;
import tools.jackson.databind.json.JsonMapper;

import java.math.BigDecimal;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;

class MassTransitMessageTest {

    private final ObjectMapper mapper = new JsonMapper();

    @Test
    void readsPaymentRequestedCamelAndPascal() {
        byte[] body = """
                {"messageType":["urn:message:Element.Shared.Events:PaymentRequestedEvent"],
                 "messageId":"00000000-0000-0000-0000-000000000099",
                 "message":{"orderId":"00000000-0000-0000-0000-000000000001",
                            "amount":75.25,
                            "CustomerId":"00000000-0000-0000-0000-000000000002"}}
                """.getBytes();

        assertEquals("PaymentRequestedEvent", MassTransitMessage.typeOf(body, mapper));
        var message = MassTransitMessage.messageOf(body, mapper);
        assertEquals("00000000-0000-0000-0000-000000000001", MassTransitMessage.text(message, "orderId", "OrderId"));
        assertEquals("00000000-0000-0000-0000-000000000002", MassTransitMessage.text(message, "customerId", "CustomerId"));
        assertEquals(new BigDecimal("75.25"), MassTransitMessage.decimal(message, "amount", "Amount"));
    }

    @Test
    void nullCamelFieldFallsBackToPascalAndMissingFieldsGiveDefaults() {
        byte[] body = """
                {"messageType":[],
                 "messageId":null,
                 "message":{"orderId":null,"OrderId":"00000000-0000-0000-0000-000000000003"}}
                """.getBytes();

        assertNull(MassTransitMessage.typeOf(body, mapper));
        assertNull(MassTransitMessage.messageIdOf(body, mapper));
        var message = MassTransitMessage.messageOf(body, mapper);
        assertEquals("00000000-0000-0000-0000-000000000003", MassTransitMessage.text(message, "orderId", "OrderId"));
        assertNull(MassTransitMessage.text(message, "customerId", "CustomerId"));
        assertEquals(BigDecimal.ZERO, MassTransitMessage.decimal(message, "amount", "Amount"));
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
    void publishBodyRoundTripsThroughTheReaders() {
        var payload = mapper.createObjectNode().put("orderId", "00000000-0000-0000-0000-000000000004");

        UUID messageId = UUID.randomUUID();
        byte[] body = MassTransitMessage.publishBody(mapper, "PaymentProcessedEvent", payload, messageId);

        assertEquals("PaymentProcessedEvent", MassTransitMessage.typeOf(body, mapper));
        assertEquals(messageId.toString(), MassTransitMessage.messageIdOf(body, mapper));
        var message = MassTransitMessage.messageOf(body, mapper);
        assertEquals("00000000-0000-0000-0000-000000000004", MassTransitMessage.text(message, "orderId", "OrderId"));
        assertEquals("Element.Shared.Events:PaymentProcessedEvent", MassTransitMessage.exchange("PaymentProcessedEvent"));
    }
}
