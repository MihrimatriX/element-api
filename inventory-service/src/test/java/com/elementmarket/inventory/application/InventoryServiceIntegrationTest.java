package com.elementmarket.inventory.application;

import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.PermanentRefusalException;
import com.elementmarket.inventory.domain.ReserveOutcome;
import com.elementmarket.inventory.domain.Symbol;
import com.elementmarket.inventory.infrastructure.OutboxRelay;
import com.elementmarket.inventory.support.PostgresTest;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.dao.DataIntegrityViolationException;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

import static com.elementmarket.inventory.domain.ReserveOutcome.*;
import static org.junit.jupiter.api.Assertions.*;

/**
 * Runs the use cases against a real PostgreSQL to prove what the tests with fakes cannot: stock, reservation and
 * outbox commit together and the SQL keeps what the domain decided. Races between transactions are in
 * {@link InventoryConcurrencyTest}.
 */
class InventoryServiceIntegrationTest extends PostgresTest {

    private InventoryService service;

    @BeforeEach
    void setUp() {
        service = new InventoryService(stock, outbox, tx, DEFAULT_STOCK);
    }

    @Test
    void concurrentReservationsNeverOversell() throws Exception {
        ExecutorService pool = Executors.newFixedThreadPool(8);
        List<Callable<ReserveOutcome>> orders = new ArrayList<>();
        for (int i = 0; i < 20; i++) {
            orders.add(() -> service.reserveForOrder(submit(UUID.randomUUID(), "au", "10")).orElseThrow());
        }
        List<ReserveOutcome> outcomes = new ArrayList<>();
        for (Future<ReserveOutcome> outcome : pool.invokeAll(orders)) {
            outcomes.add(outcome.get());
        }
        pool.shutdown();

        assertEquals(10, outcomes.stream().filter(o -> o == RESERVED).count());
        assertEquals(10, outcomes.stream().filter(o -> o == INSUFFICIENT_STOCK).count());
        assertEquals(0, new BigDecimal("100").compareTo(reservedOf("AU")));
        assertEquals(10, countOutbox("StockReservedEvent"));
        assertEquals(10, countOutbox("StockReservationFailedEvent"));
    }

    @Test
    void aRedeliveredMessageIsAppliedOnceAndAReplayIsConfirmedWithoutReservingAgain() {
        UUID order = UUID.randomUUID();
        ReserveStock delivery = submit(order, "AU", "10");
        assertEquals(RESERVED, service.reserveForOrder(delivery).orElseThrow());
        assertTrue(service.reserveForOrder(delivery).isEmpty(), "same delivery skipped");
        assertEquals(ALREADY_RESERVED,
                service.reserveForOrder(submit(order, "AU", "10")).orElseThrow());

        assertEquals(0, new BigDecimal("10").compareTo(reservedOf("AU")));
        assertEquals(2, countOutbox("StockReservedEvent"), "the replay is confirmed again");
    }

    @Test
    void stockAndOutboxCommitOrRollBackTogether() {
        Outbox broken = (type, payload) -> { throw new IllegalStateException("outbox down"); };
        InventoryService failing =
                new InventoryService(stock, broken, tx, DEFAULT_STOCK);
        UUID order = UUID.randomUUID();
        ReserveStock delivery = submit(order, "AU", "10");

        assertThrows(IllegalStateException.class, () -> failing.reserveForOrder(delivery));

        assertEquals(0, count("stock_items"), "seed and reservation rolled back");
        assertEquals(0, count("stock_reservations"));
        assertEquals(0, count("processed_messages"), "dedupe mark rolled back, so the redelivery is applied");
        assertEquals(RESERVED, service.reserveForOrder(delivery).orElseThrow());
        assertEquals(0, new BigDecimal("10").compareTo(reservedOf("AU")));
    }

    @Test
    void releaseAndFulfilMoveTheReservedRowExactlyOnce() {
        UUID released = UUID.randomUUID();
        service.reserveForOrder(submit(released, "AU", "10"));
        // The release event names another symbol: the reservation row, not the event, decides what is given back.
        service.releaseOrder(release(released, "FE"));
        service.releaseOrder(release(released, "AU"));
        assertEquals(0, reservedOf("AU").signum());
        assertEquals("Released", statusOf(released));
        assertEquals(ALREADY_HANDLED,
                service.reserveForOrder(submit(released, "AU", "10")).orElseThrow());

        UUID shipped = UUID.randomUUID();
        service.reserveForOrder(submit(shipped, "AU", "10"));
        service.fulfillOrder(complete(shipped));
        service.fulfillOrder(complete(shipped));
        service.releaseOrder(release(shipped, "AU"));
        assertEquals(0, new BigDecimal("90").compareTo(stockOf("AU")));
        assertEquals(0, reservedOf("AU").signum());
        assertEquals("Fulfilled", statusOf(shipped));
        assertEquals(2, countOutbox("StockReservedEvent"), "a closed order is never announced again");
    }

    @Test
    void aReleaseBeforeItsReservationStopsTheLateSubmit() {
        UUID order = UUID.randomUUID();
        service.releaseOrder(release(order, "?"));
        assertEquals("Released", statusOf(order));

        assertEquals(ALREADY_HANDLED, service.reserveForOrder(submit(order, "AU", "10")).orElseThrow());
        assertEquals(0, count("stock_items"), "nothing was reserved");
        assertEquals(0, count("outbox"));
    }

    @Test
    void topUpRefillsOnlyWhatFellBelowTheDefault() {
        service.reserveForOrder(submit(UUID.randomUUID(), "AU", "10"));
        UUID bought = UUID.randomUUID();
        service.reserveForOrder(submit(bought, "FE", "40"));
        service.fulfillOrder(complete(bought));
        service.restock(sale(UUID.randomUUID(), "cu", "5"));
        BigDecimal defaultStock = service.stockOf(Symbol.of("AU")).stock().value();

        assertEquals(1, service.topUpStock(), "only iron was sold below the default");

        assertEquals(0, defaultStock.compareTo(service.stockOf(Symbol.of("FE")).stock().value()));
        assertEquals(0, defaultStock.add(new BigDecimal("5")).compareTo(service.stockOf(Symbol.of("CU")).stock().value()),
                "stock above the default is left alone");
        assertEquals(0, new BigDecimal("10").compareTo(service.stockOf(Symbol.of("AU")).reserved().value()),
                "an open reservation survives the top-up");
    }

    @Test
    void restockAddsSoldGramsOncePerSale() {
        UUID sale = UUID.randomUUID();
        service.restock(sale(sale, "au", "2.5"));
        service.restock(sale(sale, "au", "2.5"));

        assertEquals(0, new BigDecimal("102.5").compareTo(stockOf("AU")));
        assertEquals("Sold", statusOf(sale));
    }

    @Test
    void refusedReservationsCarryTheWireReasons() {
        UUID invalid = UUID.randomUUID();
        UUID tooMuch = UUID.randomUUID();
        assertEquals(INVALID_QUANTITY, service.reserveForOrder(submit(invalid, "AU", "0")).orElseThrow());
        assertEquals(INVALID_QUANTITY, service.reserveForOrder(submit(UUID.randomUUID(), "?", "1")).orElseThrow());
        assertEquals(INSUFFICIENT_STOCK,
                service.reserveForOrder(submit(tooMuch, "AU", "100.0001")).orElseThrow());

        assertEquals("Quantity must be positive.", reasonFor(invalid));
        assertEquals("Insufficient stock. Available: 100.0000g.", reasonFor(tooMuch));
    }

    @Test
    void theDatabaseRejectsNegativeStockAndOversellingEvenIfCodeTriedIt() {
        service.reserveForOrder(submit(UUID.randomUUID(), "AU", "10"));
        assertThrows(DataIntegrityViolationException.class,
                () -> jdbc.update("UPDATE stock_items SET stock_grams = -1, reserved_grams = 0 WHERE symbol = 'AU'"));
        assertThrows(DataIntegrityViolationException.class,
                () -> jdbc.update("UPDATE stock_items SET reserved_grams = stock_grams + 1 WHERE symbol = 'AU'"));
        assertThrows(DataIntegrityViolationException.class,
                () -> jdbc.update("UPDATE stock_reservations SET status = 'Lost'"));
    }

    @Test
    void everyStockChangeQueuesTheStoredLevelWithTheNextVersion() {
        UUID order = UUID.randomUUID();
        service.reserveForOrder(submit(order, "au", "10"));
        service.fulfillOrder(complete(order));
        service.restock(sale(UUID.randomUUID(), "AU", "2.5"));
        UUID cancelled = UUID.randomUUID();
        service.reserveForOrder(submit(cancelled, "AU", "4"));
        service.releaseOrder(release(cancelled, "AU"));

        // reserve, fulfil, restock, reserve, release: five changes, each announced with the row as stored.
        assertEquals(
                List.of("AU 100.0000 10.0000 v1", "AU 90.0000 0.0000 v2", "AU 92.5000 0.0000 v3",
                        "AU 92.5000 4.0000 v4", "AU 92.5000 0.0000 v5"),
                announcedLevels());
        assertEquals(5L, jdbc.queryForObject("SELECT version FROM stock_items WHERE symbol = 'AU'", Long.class));
    }

    @Test
    void aRefusedOrRepeatedRequestAnnouncesNoLevel() {
        UUID order = UUID.randomUUID();
        service.reserveForOrder(submit(order, "AU", "10"));
        service.reserveForOrder(submit(order, "AU", "10"));
        service.reserveForOrder(submit(UUID.randomUUID(), "AU", "1000"));
        service.fulfillOrder(complete(UUID.randomUUID()));

        assertEquals(List.of("AU 100.0000 10.0000 v1"), announcedLevels(), "only the one real change");
    }

    @Test
    void topUpAnnouncesEveryRaisedSymbolInOneEvent() {
        for (String symbol : List.of("FE", "CU")) {
            UUID bought = UUID.randomUUID();
            service.reserveForOrder(submit(bought, symbol, "40"));
            service.fulfillOrder(complete(bought));
        }
        jdbc.execute("TRUNCATE outbox");

        assertEquals(2, service.topUpStock());
        assertEquals(0, service.topUpStock(), "nothing left to raise");

        assertEquals(1, countOutbox("StockLevelsChangedEvent"), "one event for the run, none for the empty one");
        assertEquals(List.of("CU 100.0000 0.0000 v3", "FE 100.0000 0.0000 v3"), announcedLevels().stream().sorted().toList());
    }

    @Test
    void aBrokenShelfDoesNotStopTheTopUpOfTheOthersAndIsRepairedByIt() {
        service.reserveForOrder(submit(UUID.randomUUID(), "AU", "10"));
        service.fulfillOrder(complete(jdbc.queryForObject("SELECT order_id FROM stock_reservations", UUID.class)));
        storeBrokenShelf("FE", "5", "9");
        storeBrokenShelf("CU", "50", "120");
        storeBrokenShelf("ZN", "5", "-1");
        storeBrokenShelf("PB", "150", "180");
        storeBrokenShelf("SN", "150", "-1");

        assertEquals(6, service.topUpStock());

        assertEquals(DEFAULT_STOCK, service.stockOf(Symbol.of("AU")).stock());
        assertEquals(Grams.of("91"), service.stockOf(Symbol.of("FE")).available());
        assertEquals(Grams.of("120"), service.stockOf(Symbol.of("CU")).stock(), "never below what orders already hold");
        assertEquals(DEFAULT_STOCK, service.stockOf(Symbol.of("ZN")).available());
        assertEquals(Grams.of("180"), service.stockOf(Symbol.of("PB")).stock(), "repaired although it holds enough");
        assertEquals(Grams.of("150"), service.stockOf(Symbol.of("SN")).available(), "a repair never takes stock away");
        assertEquals(RESERVED, service.reserveForOrder(submit(UUID.randomUUID(), "FE", "1")).orElseThrow(), "on sale again");
        assertEquals(0, service.topUpStock());
    }

    @Test
    void anEventAboutABrokenShelfIsRefusedForGood() {
        storeBrokenShelf("FE", "5", "9");
        assertThrows(PermanentRefusalException.class, () -> service.reserveForOrder(submit(UUID.randomUUID(), "FE", "1")));

        // An open reservation the shelf knows nothing about.
        UUID order = UUID.randomUUID();
        service.reserveForOrder(submit(order, "AU", "10"));
        jdbc.update("UPDATE stock_items SET reserved_grams = 0 WHERE symbol = 'AU'");
        assertThrows(PermanentRefusalException.class, () -> service.releaseOrder(release(order, "AU")));
        assertThrows(PermanentRefusalException.class, () -> service.fulfillOrder(complete(order)));
        assertEquals("Reserved", statusOf(order));
    }

    @Test
    void theWholeShelfReadListsStoredSymbolsAndTheDefault() {
        service.reserveForOrder(submit(UUID.randomUUID(), "fe", "40"));
        service.reserveForOrder(submit(UUID.randomUUID(), "au", "10"));

        StockOverview shelf = service.allStock();

        assertEquals(DEFAULT_STOCK, shelf.defaultStock());
        assertEquals(List.of("AU", "FE"), shelf.levels().stream().map(StockLevel::symbol).toList());
        assertEquals(Grams.of("90"), shelf.levels().getFirst().available());
        assertEquals(1, shelf.levels().getFirst().version());
    }

    @Test
    void aBrokenShelfDoesNotHideTheOthers() {
        service.reserveForOrder(submit(UUID.randomUUID(), "au", "10"));
        storeBrokenShelf("FE", "5", "9");

        assertEquals(List.of(Grams.of("90"), Grams.ZERO),
                service.allStock().levels().stream().map(StockLevel::available).toList());
    }

    @Test
    void thePublicReadNeverWrites() {
        assertEquals(DEFAULT_STOCK, service.stockOf(Symbol.of("fe")).available());
        assertEquals(Symbol.of("FE"), service.stockOf(Symbol.of("fe")).symbol());
        assertEquals(0, count("stock_items"));
    }

    @Test
    void theRelayPublishesEachPendingEventOnceWithItsRowIdAsMessageId() {
        // A refused order queues exactly one event (no stock change, so no level event beside the reply).
        service.reserveForOrder(submit(UUID.randomUUID(), "AU", "0"));
        UUID rowId = jdbc.queryForObject("SELECT id FROM outbox", UUID.class);

        List<UUID> sent = new ArrayList<>();
        OutboxRelay failingRelay = new OutboxRelay(jdbc, tx, (id, type, json) -> { throw new IllegalStateException("broker down"); });
        assertThrows(IllegalStateException.class, failingRelay::publishPending);
        assertEquals(1, jdbc.queryForObject("SELECT count(*) FROM outbox WHERE published_at IS NULL", Integer.class),
                "a failed publish leaves the row pending");

        OutboxRelay relay = new OutboxRelay(jdbc, tx, (id, type, json) -> sent.add(id));
        relay.publishPending();
        relay.publishPending();
        assertEquals(List.of(rowId), sent);
    }

    private static String reasonFor(UUID orderId) {
        return jdbc.queryForObject(
                "SELECT payload->>'reason' FROM outbox WHERE payload->>'orderId' = ?", String.class, orderId.toString());
    }

    /** Every level in the queued StockLevelsChangedEvent rows, oldest event first: "SYMBOL stock reserved vN". */
    private static List<String> announcedLevels() {
        return jdbc.queryForList(
                """
                SELECT item->>'symbol' || ' ' || (item->>'stockGrams') || ' ' || (item->>'reservedGrams')
                       || ' v' || (item->>'version')
                FROM outbox, jsonb_array_elements(payload->'items') AS item
                WHERE event_type = 'StockLevelsChangedEvent'
                ORDER BY (item->>'version')::bigint, item->>'symbol'
                """,
                String.class);
    }

    private static int countOutbox(String eventType) {
        return jdbc.queryForObject("SELECT count(*) FROM outbox WHERE event_type = ?", Integer.class, eventType);
    }
}
