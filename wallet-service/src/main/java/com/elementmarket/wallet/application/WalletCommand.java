package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.Symbol;

import java.util.UUID;

/**
 * What another service can ask of the wallet through the broker, in this context's own words. The set is closed,
 * so the listener's switch does not compile until a new command has a use case.
 */
public sealed interface WalletCommand {

    /** The saga reserved the stock and wants the order paid. Symbol may be null; it is only written to the ledger. */
    record ChargeOrder(Delivery delivery, UUID customerId, Money amount, Symbol symbol, Grams grams)
            implements WalletCommand {}

    /** The order failed or was cancelled: whatever it was charged goes back. Symbol may be null. */
    record RefundOrder(Delivery delivery, UUID customerId, Symbol symbol, Grams grams) implements WalletCommand {}

    /** The order was delivered: its grams go into the holdings. The label may be null. */
    record CreditAssets(
            Delivery delivery, UUID customerId, Symbol symbol, Grams grams, Money totalPrice, String compoundSlug,
            String productLabel) implements WalletCommand {}

    /** The account was deleted: everything stored for it goes. */
    record EraseAccount(UUID userId) implements WalletCommand {}
}
