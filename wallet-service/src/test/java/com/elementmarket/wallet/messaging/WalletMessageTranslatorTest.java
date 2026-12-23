package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.WalletCommand;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.Symbol;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.junit.jupiter.params.provider.ValueSource;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.json.JsonMapper;

import java.util.Locale;
import java.util.Optional;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.*;

/** What the publishers send, in this service's words; and what happens to an event that cannot be read. */
class WalletMessageTranslatorTest {

    private static final UUID MESSAGE = UUID.fromString("00000000-0000-4000-8000-000000000099");
    private static final UUID ORDER = UUID.fromString("00000000-0000-4000-8000-000000000001");
    private static final UUID CUSTOMER = UUID.fromString("0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10");
    private static final Symbol AU = Symbol.of("AU");

    private final WalletMessageTranslator translator = new WalletMessageTranslator(
            JsonMapper.builder().enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS).build());

    @Test
    void readsAPaymentRequest() {
        ChargeOrder charge = translate(ChargeOrder.class, "PaymentRequestedEvent", """
                {"orderId":"%s","customerId":"%s","amount":75.25,"elementSymbol":"au","quantity":1.5}
                """.formatted(ORDER, CUSTOMER));
        assertEquals(MESSAGE, charge.delivery().messageId());
        assertEquals("PaymentRequestedEvent", charge.delivery().eventType());
        assertEquals(ORDER, charge.delivery().orderId());
        assertEquals(CUSTOMER, charge.customerId());
        assertEquals(Money.of("75.25"), charge.amount());
        assertEquals(AU, charge.symbol());
        assertEquals(Grams.of("1.5"), charge.grams());
    }

    @ParameterizedTest
    @ValueSource(strings = {"", ",\"amount\":-5", ",\"amount\":0", ",\"amount\":null"})
    void aPaymentRequestWithoutAUsableAmountStillReachesTheWalletSoTheSagaHearsNo(String amount) {
        ChargeOrder charge = translate(ChargeOrder.class, "PaymentRequestedEvent",
                "{\"orderId\":\"%s\",\"customerId\":\"%s\"%s}".formatted(ORDER, CUSTOMER, amount));
        assertEquals(Money.ZERO, charge.amount());
        assertNull(charge.symbol(), "only written to the ledger, so it may be missing");
    }

    @Test
    void readsARefundRequest() {
        RefundOrder refund = translate(RefundOrder.class, "PaymentRefundRequestedEvent", """
                {"OrderId":"%s","CustomerId":"%s","ElementSymbol":"AU","Quantity":2}
                """.formatted(ORDER, CUSTOMER));
        assertEquals(ORDER, refund.delivery().orderId());
        assertEquals(CUSTOMER, refund.customerId());
        assertEquals(AU, refund.symbol());
        assertEquals(Grams.of("2"), refund.grams());
    }

    @ParameterizedTest
    @CsvSource(nullValues = "missing", value = {"missing, elemental", "' ', elemental", "sodium-chloride, sodium-chloride"})
    void readsDeliveredAssets(String slug, String expected) {
        CreditAssets credit = translate(CreditAssets.class, "AssetsCreditedEvent", """
                {"orderId":"%s","customerId":"%s","elementSymbol":"NA","quantity":2,"totalPrice":40.5,
                 "productLabel":"Salt"%s}
                """.formatted(ORDER, CUSTOMER, slug == null ? "" : ",\"compoundSlug\":\"" + slug + "\""));
        assertEquals(Symbol.of("NA"), credit.symbol());
        assertEquals(Grams.of("2"), credit.grams());
        assertEquals(Money.of("40.5"), credit.totalPrice());
        assertEquals(expected, credit.compoundSlug());
        assertEquals("Salt", credit.productLabel());
    }

    @Test
    void readsADeletedAccountInWhateverCasingThePublisherUses() {
        // identity-service is .NET (MassTransit writes camelCase); the readers also accept PascalCase.
        assertEquals(new EraseAccount(CUSTOMER), translate(EraseAccount.class, "UserDeletedEvent",
                "{\"userId\":\"%s\",\"deletedAt\":\"2026-11-30T10:00:00Z\"}".formatted(CUSTOMER)));
        assertEquals(new EraseAccount(CUSTOMER), translate(EraseAccount.class, "UserDeletedEvent",
                "{\"UserId\":\"%s\"}".formatted(CUSTOMER.toString().toUpperCase(Locale.ROOT))));
    }

    @Test
    void aRedeliveryWithoutAMessageIdIsStillRecognised() {
        byte[] body = """
                {"messageType":["urn:message:Element.Shared.Events:PaymentRefundRequestedEvent"],
                 "message":{"orderId":"%s","customerId":"%s"}}
                """.formatted(ORDER, CUSTOMER).getBytes();
        RefundOrder first = (RefundOrder) translator.translate(body).orElseThrow();
        RefundOrder second = (RefundOrder) translator.translate(body).orElseThrow();
        assertEquals(first.delivery(), second.delivery());
    }

    @Test
    void anEventOfAnotherKindIsNotOurs() {
        assertEquals(Optional.empty(), translator.translate(envelope("OrderShippedEvent", "{}")));
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "{\"customerId\":\"0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10\",\"amount\":5}",
        "{\"orderId\":\"00000000-0000-4000-8000-000000000001\",\"amount\":5}",
        "{\"orderId\":\"not-an-id\",\"customerId\":\"0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10\",\"amount\":5}",
        "{\"orderId\":\"00000000-0000-4000-8000-000000000001\",\"customerId\":\"0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10\",\"amount\":5,\"quantity\":-1}",
        "{\"orderId\":\"00000000-0000-4000-8000-000000000001\",\"customerId\":\"0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10\",\"amount\":\"lots\"}",
        "null"
    })
    void aPaymentRequestThatCannotBeReadIsNeverDropped(String event) {
        assertThrows(MalformedMessageException.class,
                () -> translator.translate(envelope("PaymentRequestedEvent", event)));
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "\"quantity\":2,\"totalPrice\":5",
        "\"elementSymbol\":\"AU\",\"totalPrice\":5",
        "\"elementSymbol\":\"AU\",\"quantity\":0.00001,\"totalPrice\":5",
        "\"elementSymbol\":\"AU\",\"quantity\":2",
        "\"elementSymbol\":\"AU\",\"quantity\":true,\"totalPrice\":5",
        "\"elementSymbol\":\"AU\",\"quantity\":2,\"totalPrice\":-5"
    })
    void paidGramsThatCannotBeReadAreNeverDropped(String fields) {
        String event = "{\"orderId\":\"%s\",\"customerId\":\"%s\",%s}".formatted(ORDER, CUSTOMER, fields);
        assertThrows(MalformedMessageException.class,
                () -> translator.translate(envelope("AssetsCreditedEvent", event)));
    }

    @ParameterizedTest
    @ValueSource(strings = {"{\"deletedAt\":\"2026-11-30T10:00:00Z\"}", "{\"userId\":\"not-an-id\"}"})
    void aDeletionThatNamesNobodyIsNeverDropped(String event) {
        assertThrows(MalformedMessageException.class,
                () -> translator.translate(envelope("UserDeletedEvent", event)));
    }

    @ParameterizedTest
    @ValueSource(strings = {"not json", "{}", "[]", ""})
    void bytesThatAreNoEnvelopeAreMalformed(String body) {
        assertThrows(MalformedMessageException.class, () -> translator.translate(body.getBytes()));
    }

    private <T extends WalletCommand> T translate(Class<T> expected, String eventType, String eventJson) {
        return assertInstanceOf(expected, translator.translate(envelope(eventType, eventJson)).orElseThrow());
    }

    private static byte[] envelope(String eventType, String eventJson) {
        return """
                {"messageType":["urn:message:Element.Shared.Events:%s"],"messageId":"%s","message":%s}
                """.formatted(eventType, MESSAGE, eventJson).getBytes();
    }
}
