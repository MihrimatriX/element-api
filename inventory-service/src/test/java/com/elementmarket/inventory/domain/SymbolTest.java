package com.elementmarket.inventory.domain;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.NullSource;
import org.junit.jupiter.params.provider.ValueSource;

import java.util.Locale;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

class SymbolTest {

    @Test
    void oneElementHasOneSpelling() {
        assertEquals(Symbol.of("AU"), Symbol.of("au"));
        assertEquals("AU", Symbol.of("Au").value());
    }

    @Test
    void upperCaseDoesNotFollowTheLanguageOfTheMachine() {
        Locale before = Locale.getDefault();
        try {
            // In Turkish the capital of "i" is "İ", so lithium would become a symbol nobody else knows.
            Locale.setDefault(Locale.forLanguageTag("tr-TR"));
            assertEquals("LI", Symbol.of("li").value());
        } finally {
            Locale.setDefault(before);
        }
    }

    @ParameterizedTest
    @NullSource
    @ValueSource(strings = {"", "  ", "ABCDEFGHIJK"})
    void refusesWhatTheColumnCannotHold(String text) {
        assertThrows(IllegalArgumentException.class, () -> Symbol.of(text));
    }

    @Test
    void aMissingSymbolCanBeWrittenDownButIsNotAnElement() {
        assertEquals("?", Symbol.UNKNOWN.value());
        assertFalse(Symbol.of("?").isKnown());
        assertTrue(Symbol.of("AU").isKnown());
    }
}
