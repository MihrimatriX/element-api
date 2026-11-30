package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.LedgerEntry;
import com.elementmarket.wallet.domain.Money;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

/**
 * One page of a user's ledger, newest first. {@code next} is where the following (older) page starts,
 * or null when this page reached the oldest line.
 */
public record LedgerPage(List<Line> lines, Cursor next) {

    /** A stored ledger line as its owner reads it. Symbol, grams and order are null where the kind has none. */
    public record Line(
            UUID id, LedgerEntry.Kind kind, Money amount, String symbol, Grams grams, UUID orderId,
            String compoundSlug, Instant createdAt) {

        /** The change this line made to the balance: negative for a purchase, positive otherwise. */
        public BigDecimal delta() {
            return kind.signum() < 0 ? amount.amount().negate() : amount.amount();
        }
    }

    /**
     * The line a page ended on. Lines are ordered by time and then by id, because two lines can share a
     * timestamp; a cursor of the time alone would skip or repeat one of them.
     */
    public record Cursor(Instant createdAt, UUID id) {

        private static final long MICROS_PER_SECOND = 1_000_000;
        private static final char SEPARATOR = '_';

        /** Text form handed to the client: microseconds since the epoch (the column's precision), then the id. */
        public String encode() {
            long micros = Math.addExact(
                    Math.multiplyExact(createdAt.getEpochSecond(), MICROS_PER_SECOND), createdAt.getNano() / 1_000);
            return micros + String.valueOf(SEPARATOR) + id;
        }

        /** Reads what {@link #encode} wrote; empty for anything else. */
        public static Optional<Cursor> parse(String text) {
            if (text == null) {
                return Optional.empty();
            }
            int split = text.indexOf(SEPARATOR);
            if (split <= 0) {
                return Optional.empty();
            }
            try {
                long micros = Long.parseLong(text.substring(0, split));
                String idText = text.substring(split + 1);
                UUID id = UUID.fromString(idText);
                // UUID.fromString also accepts short forms such as "1-1-1-1-1"; only the canonical text is ours.
                if (micros < 0 || !id.toString().equalsIgnoreCase(idText)) {
                    return Optional.empty();
                }
                Instant createdAt = Instant.ofEpochSecond(
                        micros / MICROS_PER_SECOND, (micros % MICROS_PER_SECOND) * 1_000);
                return Optional.of(new Cursor(createdAt, id));
            } catch (IllegalArgumentException notOurs) {
                return Optional.empty();
            }
        }
    }
}
