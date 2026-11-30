package com.elementmarket.wallet.domain;

import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import org.junit.jupiter.api.Test;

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
}
