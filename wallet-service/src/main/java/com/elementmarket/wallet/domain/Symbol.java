package com.elementmarket.wallet.domain;

import java.util.Locale;

/**
 * Chemical symbol as the key of a holding. Always upper case, so "au" and "AU" can never become two holdings of
 * the same element. At most 10 characters, like the symbol columns; whether the element exists is the catalogue's
 * business.
 */
public record Symbol(String value) {

    public static final int MAX_LENGTH = 10;

    public Symbol {
        if (value == null || value.isBlank() || value.length() > MAX_LENGTH) {
            throw new IllegalArgumentException("not a chemical symbol: " + value);
        }
        value = value.toUpperCase(Locale.ROOT);
    }

    public static Symbol of(String value) {
        return new Symbol(value);
    }

    @Override
    public String toString() {
        return value;
    }
}
