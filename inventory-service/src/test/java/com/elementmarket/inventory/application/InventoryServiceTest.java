package com.elementmarket.inventory.application;

import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.ReserveOutcome;
import com.elementmarket.inventory.domain.StockItem;
import com.elementmarket.inventory.domain.Symbol;
import org.junit.jupiter.api.Test;
import org.springframework.transaction.support.TransactionOperations;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.*;

/** What each saga step answers and moves, without a database. */
class InventoryServiceTest {

    private record Event(String type, Map<String, Object> payload) {}

    private static final Symbol AU = Symbol.of("AU");

    private final UUID order = UUID.randomUUID();
    private final InMemoryStock stock = new InMemoryStock();
    private final List<Event> outbox = new ArrayList<>();
    private final InventoryService service = new InventoryService(
            stock, (type, payload) -> outbox.add(new Event(type, payload)),
            TransactionOperations.withoutTransaction(), Grams.of("100"));

    @Test
    void aNewOrderHoldsItsGramsAndTheLevelIsAnnouncedBeforeTheReply() {
        assertEquals(Optional.of(ReserveOutcome.RESERVED), service.reserveForOrder(submit(AU, "30")));
        assertEquals(List.of("StockLevelsChangedEvent", "StockReservedEvent"), types());
        assertEquals(Map.of("orderId", order.toString()), outbox.getLast().payload());
        assertEquals(Grams.of("70"), service.stockOf(AU).available());
    }

    @Test
    void everyRefusalNamesItsReasonAndMovesNothing() {
        assertEquals("Insufficient stock. Available: 100.0000g.", reasonFor(submit(AU, "100.0001")));
        assertEquals("Quantity must be positive.", reasonFor(submit(AU, "0")));
        assertEquals("Quantity must be positive.", reasonFor(submit(Symbol.UNKNOWN, "1")));
        assertTrue(stock.reservations.isEmpty());
        assertFalse(stock.items.containsKey(Symbol.UNKNOWN), "no shelf for an element nobody named");
    }

    @Test
    void aRepeatedSubmitIsConfirmedAgainWhileOpenAndIgnoredOnceClosed() {
        service.reserveForOrder(submit(AU, "30"));
        assertEquals(Optional.of(ReserveOutcome.ALREADY_RESERVED), service.reserveForOrder(submit(AU, "30")));
        assertEquals("StockReservedEvent", outbox.getLast().type());
        assertEquals(Grams.of("30"), service.stockOf(AU).reserved());

        service.releaseOrder(release(AU));
        outbox.clear();
        assertEquals(Optional.of(ReserveOutcome.ALREADY_HANDLED), service.reserveForOrder(submit(AU, "30")));
        assertEquals(List.of(), types());
    }

    @Test
    void anOrderIsReleasedOrCompletedButNotBoth() {
        service.reserveForOrder(submit(AU, "30"));
        service.fulfillOrder(complete());
        service.releaseOrder(release(AU));
        service.fulfillOrder(complete());
        assertEquals(Grams.of("70"), service.stockOf(AU).stock());
        assertEquals(Grams.ZERO, service.stockOf(AU).reserved());
    }

    @Test
    void aReleaseThatArrivesFirstClosesTheOrderEvenWithoutASymbol() {
        service.releaseOrder(release(Symbol.UNKNOWN));
        assertEquals(Optional.of(ReserveOutcome.ALREADY_HANDLED), service.reserveForOrder(submit(AU, "30")));
        assertTrue(stock.items.isEmpty());
    }

    @Test
    void completingAnOrderNobodyReservedChangesNothing() {
        service.fulfillOrder(complete());
        assertEquals(List.of(), types());
        assertTrue(stock.reservations.isEmpty());
    }

    @Test
    void aSaleComesBackOnceEvenUnderAnotherMessageId() {
        UUID sale = UUID.randomUUID();
        service.restock(new RestockSale(delivery("ElementSoldEvent"), sale, AU, Grams.of("2.5")));
        service.restock(new RestockSale(delivery("ElementSoldEvent"), sale, AU, Grams.of("2.5")));
        assertEquals(Grams.of("102.5"), service.stockOf(AU).stock());
        assertEquals(1, outbox.size());
    }

    @Test
    void theTopUpRaisesWhatFellBelowTheDefaultInOneAnnouncement() {
        stock.items.put(AU, new StockItem(AU, Grams.of("60"), Grams.of("10")));
        stock.items.put(Symbol.of("AG"), new StockItem(Symbol.of("AG"), Grams.of("5"), Grams.ZERO));
        stock.items.put(Symbol.of("FE"), new StockItem(Symbol.of("FE"), Grams.of("150"), Grams.ZERO));
        assertEquals(2, service.topUpStock());
        assertEquals(List.of("StockLevelsChangedEvent"), types());
        assertEquals(Grams.of("100"), service.stockOf(AU).stock());
        assertEquals(Grams.of("10"), service.stockOf(AU).reserved());
        assertEquals(Grams.of("150"), service.stockOf(Symbol.of("FE")).stock());
    }

    private Object reasonFor(ReserveStock request) {
        outbox.clear();
        service.reserveForOrder(request);
        assertEquals(List.of("StockReservationFailedEvent"), types());
        return outbox.getFirst().payload().get("reason");
    }

    private List<String> types() {
        return outbox.stream().map(Event::type).toList();
    }

    private Delivery delivery(String eventType) {
        return new Delivery(UUID.randomUUID(), eventType, order);
    }

    private ReserveStock submit(Symbol symbol, String grams) {
        return new ReserveStock(delivery("OrderSubmittedEvent"), symbol, Grams.of(grams));
    }

    private ReleaseStock release(Symbol symbol) {
        return new ReleaseStock(delivery("OrderStockReleaseEvent"), symbol);
    }

    private FulfillOrder complete() {
        return new FulfillOrder(delivery("OrderCompletedEvent"));
    }
}
