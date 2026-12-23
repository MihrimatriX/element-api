package com.elementmarket.wallet.domain;

import java.math.BigDecimal;
import java.math.MathContext;
import java.math.RoundingMode;

/**
 * What one gram costs in KREDI: above zero and never rounded. A price of 0.001676 kept as {@link Money} would
 * become 0.0017 and overpay a sale by 1.4%, so a price only turns into money once, for the whole trade.
 */
public record UnitPrice(BigDecimal kredi) {

    public UnitPrice {
        if (kredi == null || kredi.signum() <= 0) {
            throw new IllegalArgumentException("a price must be above zero: " + kredi);
        }
        kredi = kredi.stripTrailingZeros(); // 1.50 and 1.5 are the same price
    }

    public static UnitPrice of(String kredi) {
        return new UnitPrice(new BigDecimal(kredi));
    }

    /** The price per gram that was really paid in a finished trade. */
    public static UnitPrice paid(Money total, Grams grams) {
        return new UnitPrice(total.amount().divide(grams.value(), MathContext.DECIMAL64));
    }

    /** This price for a product worth {@code factor} times as much per gram. */
    public UnitPrice times(BigDecimal factor) {
        return new UnitPrice(kredi.multiply(factor));
    }

    /** The desk's price when only the last trade is known: {@code spread} (0.008 is 0.8%) below it. */
    public UnitPrice lessSpread(BigDecimal spread) {
        return times(BigDecimal.ONE.subtract(spread));
    }

    /** What the desk pays for the grams: cut down to 4 decimals, so a payout never exceeds the trade. */
    public Money payoutFor(Grams grams) {
        return new Money(kredi.multiply(grams.value()).setScale(Money.SCALE, RoundingMode.DOWN));
    }

    /** This price with the 4 decimals of an amount, for display only. */
    public Money rounded() {
        return new Money(kredi);
    }
}
