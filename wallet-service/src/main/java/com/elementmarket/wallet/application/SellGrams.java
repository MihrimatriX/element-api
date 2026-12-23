package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.WalletRepository.StoredSale;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.Symbol;

import java.nio.charset.StandardCharsets;
import java.util.UUID;

/**
 * A user's wish to sell grams to the desk. {@code compoundSlug} is null for the plain element.
 * {@code idempotencyKey} is null when the client did not send one; then a repeated request is a second sale.
 */
public record SellGrams(UUID userId, Symbol symbol, Grams grams, String compoundSlug, UUID idempotencyKey) {

    boolean isKeyed() {
        return idempotencyKey != null;
    }

    boolean isPlainElement() {
        return Holding.isPlainElement(symbol, compoundSlug);
    }

    /**
     * Ledger id this sale is stored under. A keyed one is derived from user and key, so the same request always
     * finds its own line and one account's key can never collide with another's.
     */
    UUID ledgerId() {
        return isKeyed()
                ? UUID.nameUUIDFromBytes((userId + ":" + idempotencyKey).getBytes(StandardCharsets.UTF_8))
                : UUID.randomUUID();
    }

    /** True when {@code sale} is what this request asked for before, not another sale under the same key. */
    boolean isRepeatOf(StoredSale sale) {
        boolean sameProduct = isPlainElement()
                ? sale.compoundSlug().equals(Holding.ELEMENTAL)
                : sale.compoundSlug().equalsIgnoreCase(compoundSlug);
        return sameProduct && sale.symbol().equals(symbol) && sale.grams().equals(grams);
    }
}
