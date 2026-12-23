package com.elementmarket.inventory.application;

import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Reservation;
import com.elementmarket.inventory.domain.StockItem;
import com.elementmarket.inventory.domain.Symbol;

import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.UUID;

/**
 * The repository port in plain maps, so a use case can be tested in milliseconds. It neither locks nor rolls
 * back; those promises belong to PostgreSQL and are proven in the integration tests.
 */
class InMemoryStock implements StockRepository {

    final Map<Symbol, StockItem> items = new HashMap<>();
    final Map<UUID, Reservation> reservations = new HashMap<>();
    private final Map<Symbol, Long> versions = new HashMap<>();
    private final Set<UUID> messages = new HashSet<>();

    @Override
    public boolean markDelivered(Delivery delivery) {
        return messages.add(delivery.messageId());
    }

    @Override
    public void createIfMissing(Symbol symbol, Grams defaultStock) {
        items.putIfAbsent(symbol, new StockItem(symbol, defaultStock, Grams.ZERO));
    }

    @Override
    public StockItem lock(Symbol symbol) {
        return find(symbol).orElseThrow();
    }

    @Override
    public Optional<StockItem> find(Symbol symbol) {
        return Optional.ofNullable(items.get(symbol))
                .map(item -> new StockItem(item.symbol(), item.stock(), item.reserved()));
    }

    @Override
    public List<StockLevel> raiseTo(Grams minimum) {
        return items.values().stream()
                .filter(item -> item.stock().compareTo(minimum) < 0)
                .toList().stream()
                .map(item -> save(new StockItem(item.symbol(), minimum, item.reserved())))
                .toList();
    }

    @Override
    public Optional<Reservation> lockReservation(UUID id) {
        return Optional.ofNullable(reservations.get(id));
    }

    @Override
    public StockLevel save(StockItem item) {
        items.put(item.symbol(), item);
        return level(item, versions.merge(item.symbol(), 1L, Long::sum));
    }

    @Override
    public List<StockLevel> findAll() {
        return items.values().stream().map(item -> level(item, versions.getOrDefault(item.symbol(), 0L))).toList();
    }

    @Override
    public void add(Reservation reservation) {
        if (reservations.putIfAbsent(reservation.id(), reservation) != null) {
            throw new IllegalStateException("reservation " + reservation.id() + " is taken");
        }
    }

    @Override
    public void save(Reservation reservation) {
        reservations.put(reservation.id(), reservation);
    }

    private static StockLevel level(StockItem item, long version) {
        return new StockLevel(item.symbol().value(), item.stock(), item.reserved(), version);
    }
}
