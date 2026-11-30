package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.LedgerPage.Cursor;
import com.elementmarket.wallet.application.LedgerPage.Line;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import com.elementmarket.wallet.domain.Money;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.NullSource;
import org.junit.jupiter.params.provider.ValueSource;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

class LedgerPageTest {

    private static final UUID ID = UUID.fromString("3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e");

    @Test
    void cursorKeepsTheMicrosecondOfTheColumn() {
        Cursor cursor = new Cursor(Instant.parse("2026-11-30T10:00:15.123456Z"), ID);

        assertEquals("1796032815123456_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e", cursor.encode());
        assertEquals(cursor, Cursor.parse(cursor.encode()).orElseThrow());
    }

    @ParameterizedTest
    @NullSource
    @ValueSource(strings = {
            "",
            "1796032815123456",
            "_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e",
            "yesterday_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e",
            "-5_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e",
            "99999999999999999999_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e",
            "1796032815123456_not-a-uuid",
            "1796032815123456_1-1-1-1-1",
            "1796032815123456_3f2a6c1e-8b7d-4a55-9c1e-0d6f0c1b2a3e' OR 1=1",
    })
    void cursorRefusesTextItDidNotWrite(String text) {
        assertTrue(Cursor.parse(text).isEmpty());
    }

    @Test
    void aPurchaseIsANegativeChangeAndEverythingElseAPositiveOne() {
        assertEquals(new BigDecimal("-12.5000"), line(Kind.BUY).delta());
        assertEquals(new BigDecimal("12.5000"), line(Kind.GRANT).delta());
        assertEquals(new BigDecimal("12.5000"), line(Kind.REFUND).delta());
        assertEquals(new BigDecimal("12.5000"), line(Kind.SELL).delta());
    }

    private static Line line(Kind kind) {
        return new Line(ID, kind, Money.of("12.5"), "FE", Grams.of("1"), null, "elemental", Instant.EPOCH);
    }
}
