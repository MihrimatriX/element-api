package com.elementmarket.inventory.domain;

import java.util.Locale;

/**
 * Chemical symbol as the key of a shelf. Always upper case, so "au" and "AU" can never become two stocks of the
 * same element. At most 10 characters, like the symbol columns; whether the element exists is the catalogue's
 * business.
 */
public record Symbol(String value) {

    public static final int MAX_LENGTH = 10;

    /** Stands in a message that names no element: it can be written down, but never has a shelf. */
    public static final Symbol UNKNOWN = new Symbol("?");

    public Symbol {
        if (value == null || value.isBlank() || value.length() > MAX_LENGTH) {
            throw new IllegalArgumentException("not a chemical symbol: " + value);
        }
        value = value.toUpperCase(Locale.ROOT);
    }

    public static Symbol of(String value) {
        return new Symbol(value);
    }

    public boolean isKnown() {
        return !equals(UNKNOWN);
    }

    @Override
    public String toString() {
        return value;
    }
}
