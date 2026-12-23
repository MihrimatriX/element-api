package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.OrderPayment;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.Wallet;

import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

/**
 * Persistence port of the wallet aggregate. The application layer owns this interface and the JDBC adapter
 * implements it, so the domain and use cases never depend on SQL. Every method joins the caller's transaction.
 * Lock order is always the wallet row first and everything else of that user after it, so two use cases cannot
 * deadlock.
 */
public interface WalletRepository {

    /** Records a delivery once; false when it was already processed (idempotent consumer). */
    boolean markDelivered(Delivery delivery);

    /**
     * Loads the wallet under a row lock held until the transaction ends, opening it with the welcome grant on the
     * first touch. Both are one step: an account erasure that runs at the same time cannot slip in between. Only
     * for a request of the owner; an event uses {@link #lock}.
     */
    Wallet lockOrOpen(UUID userId, Money welcomeGrant);

    /**
     * Loads the wallet under the same lock, or empty when the user has none. Nobody can open it before the
     * transaction ends either, so "there is no wallet" stays true for as long as the caller acts on it.
     */
    Optional<Wallet> lock(UUID userId);

    /** Where the order stands with this wallet; call it under the wallet's lock so it cannot change underneath. */
    OrderPayment paymentOf(UUID orderId, UUID userId);

    /**
     * Closes an order whose customer has no wallet, so that a late charge finds it refunded. Keeps the order id
     * and the time for 30 days, and nothing about the customer. Closing it again changes nothing.
     */
    void closeWithoutWallet(UUID orderId);

    /** Remembers that the order's grams were delivered; a second mark for the same order fails. */
    void markAssetsCredited(UUID orderId, UUID userId);

    /** Loads a holding under a row lock, or empty when the user owns none of it. */
    Optional<Holding> lockHolding(UUID userId, Symbol symbol, String compoundSlug);

    void save(Wallet wallet);

    /** Upserts the holding, or deletes it once empty. */
    void saveHolding(UUID userId, Holding holding);

    void record(LedgerEntry entry);

    /** Appends a ledger row under a caller-chosen id (a keyed desk sale); the plain overload picks a random one. */
    void record(UUID id, LedgerEntry entry);

    /** The desk sale stored under this ledger id, or empty when there is none. */
    Optional<StoredSale> saleUnder(UUID ledgerId);

    /** Reads without locking; empty for a user who has no wallet. */
    Optional<WalletView> view(UUID userId);

    /** Non-empty holdings ordered by symbol and compound. */
    List<Holding> holdings(UUID userId);

    /**
     * Up to {@code limit} ledger lines of the user, newest first, starting after {@code before} (null for
     * the newest). Zero-amount refunds are left out: they are the tombstones of orders that were never
     * charged, a guard for the saga and not a movement of the balance.
     */
    List<LedgerPage.Line> ledger(UUID userId, LedgerPage.Cursor before, int limit);

    /**
     * Deletes everything stored for the user (wallet, holdings, ledger, delivery marks) and the already published
     * outbox events that name the user. Returns how many rows went; 0 when nothing was stored.
     */
    int erase(UUID userId);

    record WalletView(Money balance, Instant updatedAt) {}

    /** A finished desk sale as the ledger keeps it. */
    record StoredSale(Symbol symbol, String compoundSlug, Grams grams, Money proceeds) {}
}
