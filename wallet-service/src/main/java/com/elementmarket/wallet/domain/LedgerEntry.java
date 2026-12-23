package com.elementmarket.wallet.domain;

import java.util.Locale;
import java.util.UUID;

/**
 * One line of the append-only ledger. Every balance change of the {@link Wallet} is written as one of these
 * in the same transaction, so the balance can always be explained from its history. A line that could not explain
 * anything cannot be made; the ledger_entry_shape constraint states the same rules in the database.
 */
public record LedgerEntry(
        UUID userId, Kind kind, Money amount, Symbol symbol, Grams grams, UUID orderId, String compoundSlug) {

    /** Ledger kinds as stored in the {@code kind} column. */
    public enum Kind {
        GRANT, BUY, REFUND, SELL;

        public String column() {
            return name().toLowerCase(Locale.ROOT);
        }

        /** -1 for the one kind that takes KREDI out of the wallet (a purchase), +1 for the kinds that add to it. */
        public int signum() {
            return this == BUY ? -1 : 1;
        }

        /** The kind stored under this column value; throws for a value the ledger never writes. */
        public static Kind ofColumn(String column) {
            return valueOf(column.toUpperCase(Locale.ROOT));
        }
    }

    public LedgerEntry {
        boolean belongsToAnOrder = kind == Kind.BUY || kind == Kind.REFUND;
        require(belongsToAnOrder == (orderId != null), kind, "names an order exactly when it is a purchase or a refund");
        require(kind != Kind.BUY && kind != Kind.SELL || !amount.isZero(), kind, "moves KREDI");
        require(kind != Kind.SELL || symbol != null && grams != null && !grams.isZero(), kind, "names what was sold");
    }

    public static LedgerEntry grant(UUID userId, Money amount) {
        return new LedgerEntry(userId, Kind.GRANT, amount, null, null, null, null);
    }

    public static LedgerEntry buy(UUID userId, Money amount, Symbol symbol, Grams grams, UUID orderId) {
        return new LedgerEntry(userId, Kind.BUY, amount, symbol, grams, orderId, null);
    }

    /** A zero amount is the tombstone that makes a late charge for the order return ORDER_CANCELLED. */
    public static LedgerEntry refund(UUID userId, Money amount, Symbol symbol, Grams grams, UUID orderId) {
        return new LedgerEntry(userId, Kind.REFUND, amount, symbol, grams, orderId, null);
    }

    public static LedgerEntry sell(UUID userId, Money proceeds, Symbol symbol, Grams grams, String compoundSlug) {
        return new LedgerEntry(userId, Kind.SELL, proceeds, symbol, grams, null, compoundSlug);
    }

    private static void require(boolean holds, Kind kind, String rule) {
        if (!holds) {
            throw new IllegalArgumentException("a ledger line of kind " + kind + " " + rule);
        }
    }
}
