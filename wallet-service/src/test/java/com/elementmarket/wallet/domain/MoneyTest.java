package com.elementmarket.wallet.domain;

import org.junit.jupiter.api.Test;

import java.math.BigDecimal;

import static org.junit.jupiter.api.Assertions.*;

class MoneyTest {

    @Test
    void storesFourDecimalsLikeTheNumericColumn() {
        assertEquals(new BigDecimal("1.2346"), Money.of("1.23456").amount());
        assertEquals(Money.of("5"), Money.of("5.0000"));
    }

    @Test
    void rejectsNegativeAndMissingAmounts() {
        assertThrows(IllegalArgumentException.class, () -> Money.of("-0.0001"));
        assertThrows(IllegalArgumentException.class, () -> new Money(null));
    }

    @Test
    void subtractingMoreThanHeldIsAProgrammingError() {
        assertThrows(IllegalArgumentException.class, () -> Money.of("1").minus(Money.of("2")));
        assertEquals(Money.of("0.5"), Money.of("2").minus(Money.of("1.5")));
    }
}
