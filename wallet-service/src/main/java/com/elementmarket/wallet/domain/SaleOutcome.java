package com.elementmarket.wallet.domain;

/** What a wallet answers to a sale at the desk: the KREDI it earned, or why nothing changed. */
public sealed interface SaleOutcome {

    record Sold(Money proceeds) implements SaleOutcome {}

    enum Refusal implements SaleOutcome {
        /** Worth less than 0.0001 KREDI: the grams would go for nothing. */
        TOO_SMALL,
        NO_HOLDING,
        /** The user holds some of it, but less than the sale asks for. */
        OVER_HOLDING
    }
}
