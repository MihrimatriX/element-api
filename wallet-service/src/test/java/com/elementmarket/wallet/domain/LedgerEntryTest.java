package com.elementmarket.wallet.domain;

import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import org.junit.jupiter.api.Test;

import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;

class LedgerEntryTest {

    @Test
    void onlyAPurchaseTakesKrediOutOfTheWallet() {
        assertEquals(-1, Kind.BUY.signum());
        assertEquals(1, Kind.GRANT.signum());
        assertEquals(1, Kind.REFUND.signum());
        assertEquals(1, Kind.SELL.signum());
    }

    @Test
    void everyKindReadsBackFromItsColumnValue() {
        for (Kind kind : Kind.values()) {
            assertEquals(kind, Kind.ofColumn(kind.column()));
        }
        assertThrows(IllegalArgumentException.class, () -> Kind.ofColumn("transfer"));
    }

    @Test
    void aLineThatExplainsNothingCannotBeWritten() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        Symbol gold = Symbol.of("AU");
        Grams gram = Grams.of("1");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.buy(user, Money.ZERO, gold, gram, order), "a free purchase");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.buy(user, Money.of("5"), gold, gram, null), "a purchase of no order");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.refund(user, Money.of("5"), gold, gram, null), "a refund of no order");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.sell(user, Money.ZERO, gold, gram, "elemental"), "a sale for nothing");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.sell(user, Money.of("5"), gold, Grams.ZERO, "elemental"), "a sale of nothing");
        assertThrows(IllegalArgumentException.class,
                () -> LedgerEntry.sell(user, Money.of("5"), null, gram, "elemental"), "a sale of who knows what");
        // The tombstone of an order that was never charged is the one amount of zero with a meaning.
        assertEquals(Money.ZERO, LedgerEntry.refund(user, Money.ZERO, null, Grams.ZERO, order).amount());
    }
}
