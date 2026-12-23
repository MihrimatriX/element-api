package com.elementmarket.wallet.domain;

import com.elementmarket.wallet.domain.OrderPayment.Delivered;
import com.elementmarket.wallet.domain.OrderPayment.NotCharged;
import com.elementmarket.wallet.domain.OrderPayment.Paid;
import com.elementmarket.wallet.domain.OrderPayment.Refunded;

import java.util.Optional;
import java.util.UUID;

/**
 * Aggregate root of the wallet context: one user's KREDI balance, the holdings bought with it, and the rules for
 * moving both. They only change through these methods, so "never below zero, each order charged once and then
 * delivered or refunded once, nothing sold that is not held" are checked in one place. The repository loads the
 * wallet under a row lock, which makes each decision safe against concurrent deliveries and requests.
 */
public final class Wallet {

    private final UUID userId;
    private Money balance;

    public Wallet(UUID userId, Money balance) {
        this.userId = userId;
        this.balance = balance;
    }

    /**
     * Charges a purchase once. What already happened to the order is looked at first: a refunded order is never
     * confirmed as paid again, and a paid one stays paid even if the limit was lowered since.
     */
    public ChargeOutcome charge(OrderPayment order, Money amount, Money creditLimit) {
        return switch (order) {
            case Refunded() -> ChargeOutcome.ORDER_CANCELLED;
            case Paid paid -> ChargeOutcome.ALREADY_CHARGED;
            case Delivered delivered -> ChargeOutcome.ALREADY_CHARGED;
            case NotCharged() -> chargeNow(amount, creditLimit);
        };
    }

    private ChargeOutcome chargeNow(Money amount, Money creditLimit) {
        if (amount.isZero() || amount.compareTo(creditLimit) > 0) {
            return ChargeOutcome.OVER_LIMIT;
        }
        if (balance.compareTo(amount) < 0) {
            return ChargeOutcome.INSUFFICIENT_FUNDS;
        }
        balance = balance.minus(amount);
        return ChargeOutcome.CHARGED;
    }

    /**
     * Gives back what the order was charged and returns that amount; empty when it was refunded before. An order
     * that was never charged returns zero, which the caller records so that a late charge is refused. An order
     * whose grams were delivered cannot be refunded too: the user would keep both.
     */
    public Optional<Money> refund(OrderPayment order) {
        return switch (order) {
            case Refunded() -> Optional.empty();
            case NotCharged() -> Optional.of(Money.ZERO);
            case Paid(Money amount) -> {
                balance = balance.plus(amount);
                yield Optional.of(amount);
            }
            case Delivered delivered -> throw new PermanentRefusalException("refund asked for a delivered order");
        };
    }

    /**
     * Puts the delivered grams of a paid order into the holding; false when they were put there before. A stray
     * or forged event for an unpaid or refunded order must not mint assets, so it is refused for good.
     */
    public boolean receiveAssets(OrderPayment order, Holding holding, Grams grams, Money totalPaid) {
        return switch (order) {
            case Paid paid -> {
                holding.add(grams, totalPaid);
                yield true;
            }
            case Delivered delivered -> false;
            case NotCharged() -> throw new PermanentRefusalException("assets credited for an unpaid order");
            case Refunded() -> throw new PermanentRefusalException("assets credited for a refunded order");
        };
    }

    /** Sells grams back to the desk at the given price per gram; a refused sale changes nothing. */
    public SaleOutcome sell(Holding holding, Grams grams, UnitPrice bid) {
        Money proceeds = bid.payoutFor(grams);
        if (proceeds.isZero()) {
            return SaleOutcome.Refusal.TOO_SMALL;
        }
        if (holding.isEmpty()) {
            return SaleOutcome.Refusal.NO_HOLDING;
        }
        if (!holding.covers(grams)) {
            return SaleOutcome.Refusal.OVER_HOLDING;
        }
        holding.remove(grams);
        balance = balance.plus(proceeds);
        return new SaleOutcome.Sold(proceeds);
    }

    public UUID userId() {
        return userId;
    }

    public Money balance() {
        return balance;
    }
}
