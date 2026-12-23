package com.elementmarket.wallet.domain;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.NullSource;
import org.junit.jupiter.params.provider.ValueSource;

import static org.junit.jupiter.api.Assertions.*;

class HoldingTest {

    private static final Symbol AU = Symbol.of("AU");

    @Test
    void addingRecomputesTheWeightedAverageCost() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("10"), Money.of("2"));
        gold.add(Grams.of("30"), Money.of("120"));
        // (10 x 2 + 120) / 40 = 3.5
        assertEquals(Grams.of("40"), gold.grams());
        assertEquals(Money.of("3.5"), gold.averageCost());
    }

    @Test
    void theFirstPurchaseSetsTheAverageCost() {
        Holding gold = Holding.empty(AU, "elemental", "Altın külçe");
        gold.add(Grams.of("3"), Money.of("10"));
        assertEquals(Money.of("3.3333"), gold.averageCost());
        assertEquals("Altın külçe", gold.productLabel());
    }

    @Test
    void theAverageCostIsRoundedOnceFromTheTotalPaid() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("1"), Money.of("0.0002"));
        gold.add(Grams.of("3"), Money.of("1"));
        // (0.0002 + 1) / 4 = 0.25005. Rounding 1/3 to 0.3333 first would end at 0.2500.
        assertEquals(Money.of("0.2501"), gold.averageCost());
    }

    @Test
    void removingKeepsTheAverageAndEmptiesAtZero() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("2"), Money.of("10"));
        assertFalse(gold.covers(Grams.of("2.0001")));
        gold.remove(Grams.of("2"));
        assertTrue(gold.isEmpty());
        assertEquals(Money.of("10"), gold.averageCost());
    }

    @Test
    void removingMoreThanHeldOrAddingNothingIsRejected() {
        Holding gold = new Holding(AU, "elemental", null, Grams.of("1"), Money.of("10"));
        assertThrows(IllegalArgumentException.class, () -> gold.remove(Grams.of("2")));
        assertThrows(IllegalArgumentException.class, () -> gold.add(Grams.ZERO, Money.of("5")));
        assertEquals(Grams.of("1"), gold.grams());
    }

    @ParameterizedTest
    @NullSource
    @ValueSource(strings = {"", " ", "elemental", "AU", "au", "elemental-au"})
    void theElementItselfGoesByMoreThanOneSlug(String slug) {
        assertTrue(Holding.isPlainElement(AU, slug));
    }

    @ParameterizedTest
    @ValueSource(strings = {"fe", "elemental-fe", "sodium-chloride"})
    void anotherSlugIsAProduct(String slug) {
        assertFalse(Holding.isPlainElement(AU, slug));
    }
}
