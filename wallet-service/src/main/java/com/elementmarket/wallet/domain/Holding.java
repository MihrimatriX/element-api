package com.elementmarket.wallet.domain;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.Locale;

/**
 * Grams of one element or compound product a user owns, with their weighted average purchase cost. Part of the
 * {@link Wallet} aggregate: only the wallet moves grams, always together with what they were paid or sold for.
 */
public final class Holding {

    /** Compound slug of the plain element (no compound product); matches the column default. */
    public static final String ELEMENTAL = "elemental";

    private final Symbol symbol;
    private final String compoundSlug;
    private String productLabel;
    private Grams grams;
    private Money averageCost;

    public Holding(Symbol symbol, String compoundSlug, String productLabel, Grams grams, Money averageCost) {
        this.symbol = symbol;
        this.compoundSlug = compoundSlug;
        this.productLabel = productLabel;
        this.grams = grams;
        this.averageCost = averageCost;
    }

    /** A holding the user does not own yet; the first {@link #add} sets its cost. */
    public static Holding empty(Symbol symbol, String compoundSlug, String productLabel) {
        return new Holding(symbol, compoundSlug, productLabel, Grams.ZERO, Money.ZERO);
    }

    /** True for the spellings of the element itself: no slug, "elemental", the bare symbol or "elemental-fe". */
    public static boolean isPlainElement(Symbol symbol, String slug) {
        return slug == null || slug.isBlank()
                || slug.equals(ELEMENTAL)
                || slug.equalsIgnoreCase(symbol.value())
                || slug.equals(ELEMENTAL + "-" + symbol.value().toLowerCase(Locale.ROOT));
    }

    /** Adds bought grams and moves the average cost to (old grams x old cost + total paid) / all grams. */
    void add(Grams bought, Money totalPaid) {
        if (bought.isZero()) {
            throw new IllegalArgumentException("cannot add zero grams of " + symbol);
        }
        Grams total = grams.plus(bought);
        BigDecimal totalCost = grams.value().multiply(averageCost.amount()).add(totalPaid.amount());
        averageCost = Money.of(totalCost.divide(total.value(), Money.SCALE, RoundingMode.HALF_UP));
        grams = total;
    }

    /** Takes sold grams out; the average cost of what remains does not change. */
    void remove(Grams sold) {
        if (!covers(sold)) {
            throw new IllegalArgumentException("cannot remove " + sold.value() + " g from " + grams.value() + " g");
        }
        grams = grams.minus(sold);
    }

    public boolean covers(Grams wanted) {
        return grams.compareTo(wanted) >= 0;
    }

    public boolean isEmpty() {
        return grams.isZero();
    }

    public void relabel(String productLabel) {
        this.productLabel = productLabel;
    }

    public Symbol symbol() {
        return symbol;
    }

    public String compoundSlug() {
        return compoundSlug;
    }

    public String productLabel() {
        return productLabel;
    }

    public Grams grams() {
        return grams;
    }

    public Money averageCost() {
        return averageCost;
    }
}
