package com.elementmarket.inventory.application;

import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Reservation;
import com.elementmarket.inventory.domain.ReserveOutcome;
import com.elementmarket.inventory.domain.StockItem;
import com.elementmarket.inventory.domain.Symbol;
import org.springframework.transaction.support.TransactionOperations;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.function.BiConsumer;

/**
 * Inventory use cases. Each public method that changes stock is one ACID transaction: it records the delivery,
 * locks the reservation and then the stock row, lets {@link StockItem} decide, then writes the new state and the
 * outgoing event. They commit together or not at all, so a crash can neither lose a saga reply nor send one
 * for undone work. Every stock change also queues a StockLevelsChangedEvent with the level as stored, which
 * is how other services (the catalogue's stock display) follow the shelf without asking for it.
 */
public class InventoryService {

    /** Wire reasons the order service shows to the buyer. */
    static final String INVALID_QUANTITY_REASON = "Quantity must be positive.";
    static final String INSUFFICIENT_STOCK_REASON = "Insufficient stock. Available: %sg.";
    /** Event that carries the new level of every symbol a use case changed. */
    static final String STOCK_LEVELS_CHANGED = "StockLevelsChangedEvent";

    private final StockRepository stock;
    private final Outbox outbox;
    private final TransactionOperations tx;
    private final Grams defaultStock;

    public InventoryService(StockRepository stock, Outbox outbox, TransactionOperations tx, Grams defaultStock) {
        this.stock = stock;
        this.outbox = outbox;
        this.tx = tx;
        this.defaultStock = defaultStock;
    }

    /**
     * Reserves stock for a new order once and queues the saga reply (StockReserved or StockReservationFailed).
     * Empty when this delivery was already processed. Two submits of one order that arrive together both find no
     * reservation; the second insert then breaks the primary key, its transaction rolls back, and the retry
     * finds the first one.
     */
    public Optional<ReserveOutcome> reserveForOrder(ReserveStock order) {
        return tx.execute(status -> {
            if (!stock.markDelivered(order.delivery())) {
                return Optional.<ReserveOutcome>empty();
            }
            UUID orderId = order.delivery().orderId();
            if (!order.symbol().isKnown() || order.quantity().isZero()) {
                return Optional.of(reply(orderId, ReserveOutcome.INVALID_QUANTITY, Grams.ZERO));
            }
            Optional<Reservation> existing = stock.lockReservation(orderId);
            if (existing.isPresent()) {
                return Optional.of(reply(orderId, existing.get().resubmitted(), Grams.ZERO));
            }

            StockItem item = lockOrCreate(order.symbol());
            ReserveOutcome outcome = item.reserve(order.quantity());
            if (outcome == ReserveOutcome.RESERVED) {
                announce(List.of(stock.save(item)));
                stock.add(Reservation.reserved(orderId, item.symbol(), order.quantity()));
            }
            return Optional.of(reply(orderId, outcome, item.available()));
        });
    }

    /**
     * Gives the grams of a cancelled or failed order back once. A release that arrives before its reservation
     * leaves a Released tombstone, so the late OrderSubmitted cannot hold stock forever.
     */
    public void releaseOrder(ReleaseStock order) {
        tx.executeWithoutResult(status -> {
            if (!stock.markDelivered(order.delivery())) {
                return;
            }
            UUID orderId = order.delivery().orderId();
            Optional<Reservation> existing = stock.lockReservation(orderId);
            if (existing.isEmpty()) {
                stock.add(Reservation.releasedBeforeReserve(orderId, order.symbol()));
                return;
            }
            closeOnce(existing.get(), StockItem::release);
        });
    }

    /** Takes the reserved grams of a completed order out of stock for good. */
    public void fulfillOrder(FulfillOrder order) {
        tx.executeWithoutResult(status -> {
            if (!stock.markDelivered(order.delivery())) {
                return;
            }
            stock.lockReservation(order.delivery().orderId())
                    .ifPresent(reservation -> closeOnce(reservation, StockItem::fulfill));
        });
    }

    /** Puts grams sold back at the desk into stock, once per sale id (stored as a Sold reservation row). */
    public void restock(RestockSale sale) {
        tx.executeWithoutResult(status -> {
            if (!stock.markDelivered(sale.delivery())) {
                return;
            }
            if (stock.lockReservation(sale.saleId()).isPresent()) {
                return;
            }
            StockItem item = lockOrCreate(sale.symbol());
            item.restock(sale.grams());
            announce(List.of(stock.save(item)));
            stock.add(Reservation.sale(sale.saleId(), item.symbol(), sale.grams()));
        });
    }

    /**
     * Raises every element that fell below the default stock back to it and returns how many changed.
     * Nothing else replenishes the simulated stock except customers selling back, so without this a few
     * accounts could buy out a cheap element and leave it out of stock for everyone.
     */
    public int topUpStock() {
        return tx.execute(status -> {
            List<StockLevel> raised = stock.raiseTo(defaultStock);
            announce(raised);
            return raised.size();
        });
    }

    /** Public read of the whole shelf: every stored symbol and the default that the others report. */
    public StockOverview allStock() {
        return new StockOverview(defaultStock, stock.findAll());
    }

    /** Public read: never writes or locks; an unseen symbol reports the default seed it would get. */
    public StockItem stockOf(Symbol symbol) {
        return stock.find(symbol).orElseGet(() -> new StockItem(symbol, defaultStock, Grams.ZERO));
    }

    /** Moves the grams of a reservation that is still open; a closed one was handled before. */
    private void closeOnce(Reservation reservation, BiConsumer<StockItem, Reservation> move) {
        if (!reservation.isActive()) {
            return;
        }
        // The reservation says what moves, not the event: only it knows what was really held.
        StockItem item = lockOrCreate(reservation.symbol());
        move.accept(item, reservation);
        announce(List.of(stock.save(item)));
        stock.save(reservation);
    }

    private StockItem lockOrCreate(Symbol symbol) {
        stock.createIfMissing(symbol, defaultStock);
        return stock.lock(symbol);
    }

    /** Queues one event with the stored level of every changed symbol; nothing when nothing changed. */
    private void announce(List<StockLevel> changed) {
        if (changed.isEmpty()) {
            return;
        }
        List<Map<String, Object>> items = changed.stream().map(InventoryService::wireLevel).toList();
        outbox.add(STOCK_LEVELS_CHANGED, Map.of("items", items));
    }

    private static Map<String, Object> wireLevel(StockLevel level) {
        Map<String, Object> item = new LinkedHashMap<>();
        item.put("symbol", level.symbol());
        item.put("stockGrams", level.stock().value());
        item.put("reservedGrams", level.reserved().value());
        item.put("version", level.version());
        return item;
    }

    /** Queues what the saga hears about the outcome and hands the outcome back. */
    private ReserveOutcome reply(UUID orderId, ReserveOutcome outcome, Grams available) {
        switch (outcome) {
            // A repeat of a live reservation is confirmed again; the saga ignores a reply it no longer waits for.
            case RESERVED, ALREADY_RESERVED -> outbox.add("StockReservedEvent", Map.of("orderId", orderId.toString()));
            case INVALID_QUANTITY -> refuse(orderId, INVALID_QUANTITY_REASON);
            case INSUFFICIENT_STOCK -> refuse(orderId, INSUFFICIENT_STOCK_REASON.formatted(available.value()));
            case ALREADY_HANDLED -> {
                // released or fulfilled before: nothing to announce
            }
        }
        return outcome;
    }

    private void refuse(UUID orderId, String reason) {
        outbox.add("StockReservationFailedEvent", Map.of("orderId", orderId.toString(), "reason", reason));
    }
}
