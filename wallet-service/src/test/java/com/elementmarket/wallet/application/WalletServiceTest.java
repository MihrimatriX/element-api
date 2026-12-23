package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.domain.ChargeOutcome;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.PermanentRefusalException;
import com.elementmarket.wallet.domain.Symbol;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.transaction.support.TransactionOperations;

import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.*;

/** What each saga step answers and books, without a database. */
class WalletServiceTest {

    private static final Symbol AU = Symbol.of("AU");

    private final UUID user = UUID.randomUUID();
    private final UUID order = UUID.randomUUID();
    private final InMemoryWallets wallets = new InMemoryWallets();
    private final QueuedEvents outbox = new QueuedEvents();
    private final WalletService service = service("250");

    /** Order-service asks for the balance before it accepts an order, and that opens the wallet. */
    @BeforeEach
    void theCustomerHasAWallet() {
        service.walletOf(user);
    }

    @Test
    void theFirstLookOpensTheWalletWithTheWelcomeGrant() {
        assertEquals(Money.of("100"), service.walletOf(user).balance());
        assertEquals(List.of(Kind.GRANT), wallets.kinds(), "the second look grants nothing");
    }

    @Test
    void anEventNeverOpensAWallet() {
        wallets.erase(user);
        wallets.ledger.clear();

        assertEquals(Optional.of(ChargeOutcome.NO_WALLET), service.chargeOrder(charge("40")));
        assertEquals("PaymentFailedEvent", outbox.only().type());
        assertEquals(Map.of("orderId", order.toString(), "reason", "NO_WALLET"), outbox.only().payload());
        service.refundOrder(refund());
        assertFalse(service.creditAssets(credit()), "the account was deleted while its order was delivered");

        assertTrue(wallets.balances.isEmpty());
        assertTrue(wallets.holdings(user).isEmpty());
        assertTrue(wallets.ledger.isEmpty());
    }

    @Test
    void anOrderThatWasClosedWithoutAWalletStaysClosedWhenTheCustomerOpensOne() {
        wallets.erase(user);
        service.refundOrder(refund());
        service.walletOf(user);
        assertEquals(Optional.of(ChargeOutcome.ORDER_CANCELLED), service.chargeOrder(charge("40")));
        assertEquals(Money.of("100"), wallets.balances.get(user));
    }

    @Test
    void aPaidOrderIsConfirmedToTheSaga() {
        assertEquals(Optional.of(ChargeOutcome.CHARGED), service.chargeOrder(charge("40")));
        assertEquals("PaymentProcessedEvent", outbox.only().type());
        assertEquals(Map.of("orderId", order.toString()), outbox.only().payload());
        assertEquals(List.of(Kind.GRANT, Kind.BUY), wallets.kinds());
    }

    @Test
    void aSecondRequestForAPaidOrderIsConfirmedAgainWithoutASecondCharge() {
        service.chargeOrder(charge("40"));
        assertEquals(Optional.of(ChargeOutcome.ALREADY_CHARGED), service.chargeOrder(charge("40")));
        assertEquals(List.of("PaymentProcessedEvent", "PaymentProcessedEvent"), outbox.types());
        assertEquals(Money.of("60"), wallets.balances.get(user));
    }

    @Test
    void everyRefusalNamesItsReason() {
        assertEquals("INSUFFICIENT_ELX", reasonFor("100.0001"));
        assertEquals("Credit limit exceeded (250 KREDI limit).", reasonFor("250.0001"), "the configured limit");
        assertEquals("Credit limit exceeded (250 KREDI limit).", reasonFor("0"));
        service.refundOrder(refund());
        assertEquals("ORDER_CANCELLED", reasonFor("1"));
        assertFalse(wallets.kinds().contains(Kind.BUY));
    }

    @Test
    void theDefaultLimitIsWordedAsOrderServiceWordsIt() {
        service("50000").chargeOrder(charge("50001"));
        assertEquals("Credit limit exceeded (50000 KREDI limit).", outbox.only().payload().get("reason"));
    }

    @Test
    void aRefundBeforeTheChargeClosesTheOrder() {
        service.refundOrder(refund());
        assertEquals(Optional.of(ChargeOutcome.ORDER_CANCELLED), service.chargeOrder(charge("40")));
        assertEquals(Money.of("100"), wallets.balances.get(user));
    }

    @Test
    void aSecondRefundUnderAnotherMessageIdGivesNothing() {
        service.chargeOrder(charge("40"));
        service.refundOrder(refund());
        service.refundOrder(refund());
        assertEquals(Money.of("100"), wallets.balances.get(user));
        assertEquals(List.of(Kind.GRANT, Kind.BUY, Kind.REFUND), wallets.kinds());
    }

    @Test
    void theGramsOfAnOrderAreAddedOnceAndThenTheOrderCannotBeRefunded() {
        service.chargeOrder(charge("40"));
        assertTrue(service.creditAssets(credit()));
        assertFalse(service.creditAssets(credit()), "the same order under a new message id");
        assertEquals(Grams.of("2"), service.holdingsOf(user).getFirst().grams());
        assertThrows(PermanentRefusalException.class, () -> service.refundOrder(refund()));
        assertEquals(Money.of("60"), wallets.balances.get(user));
    }

    private Object reasonFor(String amount) {
        outbox.events.clear();
        service.chargeOrder(charge(amount));
        assertEquals("PaymentFailedEvent", outbox.only().type());
        return outbox.only().payload().get("reason");
    }

    private WalletService service(String creditLimit) {
        return new WalletService(wallets, outbox, TransactionOperations.withoutTransaction(),
                Money.of(creditLimit), Money.of("100"));
    }

    private Delivery delivery(String eventType) {
        return new Delivery(UUID.randomUUID(), eventType, order);
    }

    @Test
    void aHoldingCarriesTheLabelOfItsLatestDelivery() {
        service.chargeOrder(charge("40"));
        service.creditAssets(credit());
        Delivery next = new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", UUID.randomUUID());
        service.chargeOrder(new ChargeOrder(next, user, Money.of("40"), AU, Grams.of("2")));
        service.creditAssets(new CreditAssets(
                new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", next.orderId()),
                user, AU, Grams.of("2"), Money.of("40"), "elemental", "Gold coin"));
        assertEquals("Gold coin", service.holdingsOf(user).getFirst().productLabel());
        assertEquals(Grams.of("4"), service.holdingsOf(user).getFirst().grams());
    }

    private ChargeOrder charge(String amount) {
        return new ChargeOrder(delivery("PaymentRequestedEvent"), user, Money.of(amount), AU, Grams.of("2"));
    }

    private RefundOrder refund() {
        return new RefundOrder(delivery("PaymentRefundRequestedEvent"), user, AU, Grams.of("2"));
    }

    private CreditAssets credit() {
        return new CreditAssets(
                delivery("AssetsCreditedEvent"), user, AU, Grams.of("2"), Money.of("40"), "elemental", "Gold bar");
    }
}
