package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.OrderPayment;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.Wallet;

import java.time.Instant;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.UUID;

/**
 * The repository port in plain maps, so a use case can be tested in milliseconds. It neither locks nor rolls
 * back; those promises belong to PostgreSQL and are proven in the integration tests.
 */
class InMemoryWallets implements WalletRepository {

    record HoldingKey(UUID userId, Symbol symbol, String slug) {}

    final Map<UUID, Money> balances = new HashMap<>();
    final Map<HoldingKey, Holding> holdings = new LinkedHashMap<>();
    final Map<UUID, LedgerEntry> ledger = new LinkedHashMap<>();
    private final Set<UUID> messages = new HashSet<>();
    private final Set<UUID> deliveredOrders = new HashSet<>();
    private final Set<UUID> closedOrders = new HashSet<>();

    void open(UUID userId, String balance) {
        balances.put(userId, Money.of(balance));
    }

    void hold(UUID userId, Symbol symbol, String slug, Holding holding) {
        holdings.put(new HoldingKey(userId, symbol, slug), holding);
    }

    List<LedgerEntry.Kind> kinds() {
        return ledger.values().stream().map(LedgerEntry::kind).toList();
    }

    @Override
    public boolean markDelivered(Delivery delivery) {
        return messages.add(delivery.messageId());
    }

    @Override
    public Wallet lockOrOpen(UUID userId, Money welcomeGrant) {
        if (balances.putIfAbsent(userId, welcomeGrant) == null) {
            record(LedgerEntry.grant(userId, welcomeGrant));
        }
        return new Wallet(userId, balances.get(userId));
    }

    @Override
    public Optional<Wallet> lock(UUID userId) {
        return Optional.ofNullable(balances.get(userId)).map(balance -> new Wallet(userId, balance));
    }

    @Override
    public void closeWithoutWallet(UUID orderId) {
        closedOrders.add(orderId);
    }

    @Override
    public OrderPayment paymentOf(UUID orderId, UUID userId) {
        Optional<Money> charged = amountOf(LedgerEntry.Kind.BUY, orderId);
        if (closedOrders.contains(orderId) || amountOf(LedgerEntry.Kind.REFUND, orderId).isPresent()) {
            return new OrderPayment.Refunded();
        }
        if (charged.isEmpty()) {
            return new OrderPayment.NotCharged();
        }
        return deliveredOrders.contains(orderId)
                ? new OrderPayment.Delivered(charged.get())
                : new OrderPayment.Paid(charged.get());
    }

    private Optional<Money> amountOf(LedgerEntry.Kind kind, UUID orderId) {
        return ledger.values().stream()
                .filter(line -> line.kind() == kind && orderId.equals(line.orderId()))
                .map(LedgerEntry::amount)
                .findFirst();
    }

    @Override
    public void markAssetsCredited(UUID orderId, UUID userId) {
        if (!deliveredOrders.add(orderId)) {
            throw new IllegalStateException("order " + orderId + " was marked before");
        }
    }

    @Override
    public Optional<Holding> lockHolding(UUID userId, Symbol symbol, String compoundSlug) {
        return Optional.ofNullable(holdings.get(new HoldingKey(userId, symbol, compoundSlug)));
    }

    @Override
    public void save(Wallet wallet) {
        balances.put(wallet.userId(), wallet.balance());
    }

    @Override
    public void saveHolding(UUID userId, Holding holding) {
        HoldingKey key = new HoldingKey(userId, holding.symbol(), holding.compoundSlug());
        if (holding.isEmpty()) {
            holdings.remove(key);
        } else {
            holdings.put(key, holding);
        }
    }

    @Override
    public void record(LedgerEntry entry) {
        record(UUID.randomUUID(), entry);
    }

    @Override
    public void record(UUID id, LedgerEntry entry) {
        if (ledger.putIfAbsent(id, entry) != null) {
            throw new IllegalStateException("ledger id " + id + " is taken");
        }
    }

    @Override
    public Optional<StoredSale> saleUnder(UUID ledgerId) {
        return Optional.ofNullable(ledger.get(ledgerId))
                .map(line -> new StoredSale(line.symbol(), line.compoundSlug(), line.grams(), line.amount()));
    }

    @Override
    public Optional<WalletView> view(UUID userId) {
        return Optional.ofNullable(balances.get(userId)).map(balance -> new WalletView(balance, Instant.EPOCH));
    }

    @Override
    public List<Holding> holdings(UUID userId) {
        return holdings.entrySet().stream()
                .filter(entry -> entry.getKey().userId().equals(userId))
                .map(Map.Entry::getValue)
                .toList();
    }

    @Override
    public List<LedgerPage.Line> ledger(UUID userId, LedgerPage.Cursor before, int limit) {
        List<LedgerPage.Line> lines = new ArrayList<>();
        ledger.forEach((id, line) -> lines.add(new LedgerPage.Line(
                id, line.kind(), line.amount(), null, line.grams(), line.orderId(), line.compoundSlug(), Instant.EPOCH)));
        return lines.stream().limit(limit).toList();
    }

    @Override
    public int erase(UUID userId) {
        return balances.remove(userId) == null ? 0 : 1;
    }
}
