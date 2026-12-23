package com.elementmarket.wallet.domain;

import com.elementmarket.wallet.domain.OrderPayment.Delivered;
import com.elementmarket.wallet.domain.OrderPayment.NotCharged;
import com.elementmarket.wallet.domain.OrderPayment.Paid;
import com.elementmarket.wallet.domain.OrderPayment.Refunded;
import org.junit.jupiter.api.Test;

import java.util.Optional;
import java.util.UUID;

import static com.elementmarket.wallet.domain.ChargeOutcome.*;
import static org.junit.jupiter.api.Assertions.*;

class WalletTest {

    private static final Money LIMIT = Money.of("50000");
    private static final Symbol AU = Symbol.of("AU");

    private final Wallet wallet = new Wallet(UUID.randomUUID(), Money.of("100"));

    @Test
    void chargeTakesTheAmountOnce() {
        assertEquals(CHARGED, wallet.charge(new NotCharged(), Money.of("40"), LIMIT));
        assertEquals(Money.of("60"), wallet.balance());
    }

    @Test
    void aNewChargeMustBeAboveZeroAndWithinTheLimit() {
        assertEquals(OVER_LIMIT, wallet.charge(new NotCharged(), Money.ZERO, LIMIT));
        assertEquals(OVER_LIMIT, wallet.charge(new NotCharged(), Money.of("50000.0001"), LIMIT));
        assertEquals(INSUFFICIENT_FUNDS, wallet.charge(new NotCharged(), LIMIT, LIMIT), "limit is inclusive");
        assertEquals(Money.of("100"), wallet.balance());
    }

    @Test
    void anOrderIsChargedAtMostOnce() {
        assertEquals(ALREADY_CHARGED, wallet.charge(new Paid(Money.of("40")), Money.of("40"), LIMIT));
        assertEquals(ALREADY_CHARGED, wallet.charge(new Delivered(Money.of("40")), Money.of("40"), LIMIT));
        assertEquals(Money.of("100"), wallet.balance());
    }

    @Test
    void aRefundedOrderIsNeverChargedAgain() {
        assertEquals(ORDER_CANCELLED, wallet.charge(new Refunded(), Money.of("1"), LIMIT));
        assertEquals(Money.of("100"), wallet.balance());
    }

    @Test
    void aChargeThatHappenedStaysChargedWhenTheLimitIsLoweredLater() {
        // The saga asks again after a lost reply; answering OVER_LIMIT would cancel an order that was paid.
        assertEquals(ALREADY_CHARGED, wallet.charge(new Paid(Money.of("40")), Money.of("40"), Money.of("10")));
    }

    @Test
    void chargeNeverOverdraws() {
        assertEquals(INSUFFICIENT_FUNDS, wallet.charge(new NotCharged(), Money.of("100.0001"), LIMIT));
        assertEquals(CHARGED, wallet.charge(new NotCharged(), Money.of("100"), LIMIT));
        assertTrue(wallet.balance().isZero());
    }

    @Test
    void refundGivesBackWhatWasChargedAndAnUnchargedOrderGetsAZeroTombstone() {
        assertEquals(Optional.of(Money.of("40")), wallet.refund(new Paid(Money.of("40"))));
        assertEquals(Money.of("140"), wallet.balance());
        assertEquals(Optional.of(Money.ZERO), wallet.refund(new NotCharged()));
        assertEquals(Money.of("140"), wallet.balance());
    }

    @Test
    void refundingTwiceGivesNothing() {
        assertEquals(Optional.empty(), wallet.refund(new Refunded()));
        assertEquals(Money.of("100"), wallet.balance());
    }

    @Test
    void aDeliveredOrderIsNotRefundedToo() {
        assertThrows(PermanentRefusalException.class, () -> wallet.refund(new Delivered(Money.of("40"))));
        assertEquals(Money.of("100"), wallet.balance());
    }

    @Test
    void assetsAreOnlyCreditedForAPaidAndActiveOrder() {
        Holding gold = Holding.empty(AU, "elemental", null);
        assertThrows(PermanentRefusalException.class,
                () -> wallet.receiveAssets(new NotCharged(), gold, Grams.of("1"), Money.of("10")));
        assertThrows(PermanentRefusalException.class,
                () -> wallet.receiveAssets(new Refunded(), gold, Grams.of("1"), Money.of("10")));
        assertTrue(gold.isEmpty());

        assertTrue(wallet.receiveAssets(new Paid(Money.of("10")), gold, Grams.of("1"), Money.of("10")));
        assertEquals(Grams.of("1"), gold.grams());
    }

    @Test
    void theGramsOfADeliveredOrderAreNotAddedAgain() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("1"), Money.of("10"));
        assertFalse(wallet.receiveAssets(new Delivered(Money.of("10")), gold, Grams.of("1"), Money.of("10")));
        assertEquals(Grams.of("1"), gold.grams());
    }

    @Test
    void sellPaysBidTimesGramsAndOnlyFromWhatIsHeld() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("2"), Money.of("10"));
        UnitPrice bid = UnitPrice.of("50");
        assertEquals(SaleOutcome.Refusal.OVER_HOLDING, wallet.sell(gold, Grams.of("2.0001"), bid));
        assertEquals(SaleOutcome.Refusal.NO_HOLDING,
                wallet.sell(Holding.empty(AU, "elemental", null), Grams.of("1"), bid));
        assertEquals(Money.of("100"), wallet.balance());

        assertEquals(new SaleOutcome.Sold(Money.of("75")), wallet.sell(gold, Grams.of("1.5"), bid));
        assertEquals(Money.of("175"), wallet.balance());
        assertEquals(Grams.of("0.5"), gold.grams());
    }

    @Test
    void sellingForNothingIsRefusedAndKeepsTheGrams() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("2"), Money.of("10"));
        // 0.0001 g at 0.5 is worth 0.00005 KREDI, less than the ledger can hold.
        assertEquals(SaleOutcome.Refusal.TOO_SMALL, wallet.sell(gold, Grams.of("0.0001"), UnitPrice.of("0.5")));
        assertEquals(Grams.of("2"), gold.grams());
        assertEquals(Money.of("100"), wallet.balance());
    }
}
