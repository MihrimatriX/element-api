package com.elementmarket.wallet.domain;

/**
 * Where one order stands with this wallet. An order is paid at most once and then ends in one way: its grams are
 * delivered or its money goes back, never both. Read from the ledger under the wallet lock, so it cannot change
 * while the {@link Wallet} decides.
 */
public sealed interface OrderPayment {

    /** Nothing was ever charged for the order. */
    record NotCharged() implements OrderPayment {}

    /** Charged, and neither delivered nor refunded yet. */
    record Paid(Money amount) implements OrderPayment {}

    /** Charged, and its grams are in the holdings. */
    record Delivered(Money amount) implements OrderPayment {}

    /** Cancelled: the charge went back, or the refund closed the order before it was ever charged. */
    record Refunded() implements OrderPayment {}
}
