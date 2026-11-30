package com.elementmarket.inventory.application;

import com.elementmarket.inventory.domain.Grams;

import java.util.List;

/**
 * Every symbol that has a stock row, plus the default that a symbol without a row reports. Together they
 * describe the whole shelf, so a reader can rebuild its copy from one call.
 */
public record StockOverview(Grams defaultStock, List<StockLevel> levels) {
}
