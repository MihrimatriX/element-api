package com.elementmarket.inventory.application;

import com.elementmarket.inventory.domain.Grams;

/**
 * What the shelf holds for one symbol as stored, with the row's version. The version grows by one on every
 * stock change, so a reader that keeps the highest version it saw per symbol cannot apply an older level
 * over a newer one when events arrive out of order.
 */
public record StockLevel(String symbol, Grams stock, Grams reserved, long version) {

    /** Nothing when more is reserved than there is, so that one broken row cannot hide the whole shelf. */
    public Grams available() {
        return reserved.compareTo(stock) > 0 ? Grams.ZERO : stock.minus(reserved);
    }
}
