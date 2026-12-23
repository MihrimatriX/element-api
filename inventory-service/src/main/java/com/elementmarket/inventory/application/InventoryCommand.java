package com.elementmarket.inventory.application;

import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Symbol;

import java.util.UUID;

/**
 * What another service can ask of the stock through the broker, in this context's own words. The set is closed,
 * so the listener's switch does not compile until a new command has a use case.
 */
public sealed interface InventoryCommand {

    /** A new order wants its grams held. An unknown symbol or zero grams is a request too: it is refused. */
    record ReserveStock(Delivery delivery, Symbol symbol, Grams quantity) implements InventoryCommand {}

    /** The order failed or was cancelled. The symbol is only used when the order is not known here yet. */
    record ReleaseStock(Delivery delivery, Symbol symbol) implements InventoryCommand {}

    /** The order was completed: its grams have left the shelf. */
    record FulfillOrder(Delivery delivery) implements InventoryCommand {}

    /** Somebody sold grams back to the desk; the sale id makes them count once. */
    record RestockSale(Delivery delivery, UUID saleId, Symbol symbol, Grams grams) implements InventoryCommand {}
}
