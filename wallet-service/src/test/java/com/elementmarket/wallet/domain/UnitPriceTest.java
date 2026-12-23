package com.elementmarket.wallet.domain;

import org.junit.jupiter.api.Test;

import java.math.BigDecimal;

import static org.junit.jupiter.api.Assertions.*;

class UnitPriceTest {

    @Test
    void aPayoutIsCutDownOnceForTheWholeTradeSoItNeverExceedsIt() {
        // 0.5 x 0.0001 = 0.00005: rounding half-up would pay 0.0001, twice the trade.
        assertTrue(UnitPrice.of("0.5").payoutFor(Grams.of("0.0001")).isZero());
        // 1.2345 x 0.0003 = 0.00037035: cut to 0.0003, never rounded up to 0.0004.
        assertEquals(Money.of("0.0003"), UnitPrice.of("1.2345").payoutFor(Grams.of("0.0003")));
        assertEquals(Money.of("150"), UnitPrice.of("1.5").payoutFor(Grams.of("100")));
        // The price is never rounded first: 0.001676 x 1000 g is worth 1.676, not the 1.7 of a rounded price.
        assertEquals(Money.of("1.676"), UnitPrice.of("0.001676").payoutFor(Grams.of("1000")));
    }

    /** order-service's amounts.test.ts charges the same trade 1415.819: buying rounds a tie up, selling cuts it. */
    @Test
    void aTieIsRoundedUpWhenTheUserPaysAndCutDownWhenTheDeskPays() {
        BigDecimal exact = new BigDecimal("31.1169").multiply(new BigDecimal("0.7")).multiply(new BigDecimal("65"));
        assertEquals(0, exact.compareTo(new BigDecimal("1415.81895")), "halfway between two amounts");
        assertEquals(Money.of("1415.8190"), Money.of(exact));
        assertEquals(Money.of("1415.8189"),
                UnitPrice.of("31.1169").times(new BigDecimal("0.7")).payoutFor(Grams.of("65")));
    }

    @Test
    void aPriceDerivedFromTheLastTradeKeepsItsPrecision() {
        assertEquals(UnitPrice.of("0.0015872"), UnitPrice.of("0.0016").lessSpread(new BigDecimal("0.008")));
        assertEquals(UnitPrice.of("0.00236"), UnitPrice.of("0.0016").times(new BigDecimal("1.475")));
    }

    @Test
    void thePaidPriceIsTheTotalOverTheGramsAndShownWithFourDecimals() {
        assertEquals(Money.of("3.3333"), UnitPrice.paid(Money.of("10"), Grams.of("3")).rounded());
        assertEquals(UnitPrice.of("25"), UnitPrice.paid(Money.of("50"), Grams.of("2")));
    }

    @Test
    void onlyAPriceAboveZeroIsAPrice() {
        assertThrows(IllegalArgumentException.class, () -> UnitPrice.of("0"));
        assertThrows(IllegalArgumentException.class, () -> UnitPrice.of("-1"));
        assertThrows(IllegalArgumentException.class, () -> new UnitPrice(null));
        assertEquals(UnitPrice.of("1.5"), UnitPrice.of("1.50"), "equal by value, not by how it was written");
    }
}
