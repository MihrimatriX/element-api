package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.application.WalletRepository.WalletView;
import com.elementmarket.wallet.domain.ChargeOutcome;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.OrderPayment;
import com.elementmarket.wallet.domain.Wallet;
import org.springframework.transaction.support.TransactionOperations;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

/**
 * Wallet use cases of the order saga and the account pages; selling at the desk is {@link DeskService}. Each
 * public method is one ACID transaction: it records the delivery, locks the wallet row, lets the {@link Wallet}
 * aggregate decide, then writes the new state, the ledger line and the outgoing event. They commit together or
 * not at all, so a crash can neither lose an event nor publish one for undone work.
 * <p>
 * Only the owner's own request opens a wallet, never an event. Order-service reads the balance before it accepts
 * an order, so a customer who can be charged has a wallet; one who has none deleted the account, and opening a
 * wallet for a late event would store a deleted customer again, this time for good.
 */
public class WalletService {

    /** Wire reasons the order service shows to the buyer ("ELX" is the legacy currency name, kept on purpose). */
    static final String INSUFFICIENT_FUNDS_REASON = "INSUFFICIENT_ELX";
    static final String CREDIT_LIMIT_REASON = "Credit limit exceeded (%s KREDI limit).";
    static final String ORDER_CANCELLED_REASON = "ORDER_CANCELLED";
    static final String NO_WALLET_REASON = "NO_WALLET";

    private final WalletRepository wallets;
    private final Outbox outbox;
    private final TransactionOperations tx;
    private final Money creditLimit;
    private final Money welcomeGrant;

    public WalletService(
            WalletRepository wallets, Outbox outbox, TransactionOperations tx, Money creditLimit, Money welcomeGrant) {
        this.wallets = wallets;
        this.outbox = outbox;
        this.tx = tx;
        this.creditLimit = creditLimit;
        this.welcomeGrant = welcomeGrant;
    }

    /**
     * Charges a purchase and queues the saga reply (PaymentProcessed or PaymentFailed).
     * Empty when this delivery was already processed.
     */
    public Optional<ChargeOutcome> chargeOrder(ChargeOrder order) {
        return tx.execute(status -> {
            if (!wallets.markDelivered(order.delivery())) {
                return Optional.<ChargeOutcome>empty();
            }
            ChargeOutcome outcome = wallets.lock(order.customerId())
                    .map(wallet -> charge(wallet, order))
                    .orElse(ChargeOutcome.NO_WALLET);
            queueSagaReply(order.delivery().orderId(), outcome);
            return Optional.of(outcome);
        });
    }

    private ChargeOutcome charge(Wallet wallet, ChargeOrder order) {
        UUID orderId = order.delivery().orderId();
        OrderPayment payment = wallets.paymentOf(orderId, order.customerId());
        ChargeOutcome outcome = wallet.charge(payment, order.amount(), creditLimit);
        if (outcome == ChargeOutcome.CHARGED) {
            wallets.save(wallet);
            wallets.record(LedgerEntry.buy(
                    order.customerId(), order.amount(), order.symbol(), order.grams(), orderId));
        }
        return outcome;
    }

    /**
     * Refunds a cancelled order once. An uncharged order is closed all the same, so that a late charge is refused:
     * by a zero refund in the customer's ledger, or without a customer when there is no wallet.
     */
    public void refundOrder(RefundOrder order) {
        tx.executeWithoutResult(status -> {
            if (!wallets.markDelivered(order.delivery())) {
                return;
            }
            wallets.lock(order.customerId()).ifPresentOrElse(
                    wallet -> refund(wallet, order),
                    () -> wallets.closeWithoutWallet(order.delivery().orderId()));
        });
    }

    private void refund(Wallet wallet, RefundOrder order) {
        UUID orderId = order.delivery().orderId();
        wallet.refund(wallets.paymentOf(orderId, order.customerId())).ifPresent(refunded -> {
            wallets.save(wallet);
            wallets.record(LedgerEntry.refund(
                    order.customerId(), refunded, order.symbol(), order.grams(), orderId));
        });
    }

    /**
     * Adds an order's grams once, at the price that was paid. Refused for good without a paid order behind it, so
     * the message is parked in the failed queue instead of minting sellable assets. False when there is nothing to
     * add: the order's grams were added before, or the account is gone.
     */
    public boolean creditAssets(CreditAssets order) {
        return tx.execute(status -> {
            if (!wallets.markDelivered(order.delivery())) {
                return false;
            }
            Optional<Wallet> found = wallets.lock(order.customerId());
            if (found.isEmpty()) {
                // Only a customer with a wallet can pay, so the account was deleted while its order was on its way.
                // Refusing the message would keep it, and with it the id of somebody who asked to be forgotten.
                return false;
            }
            Wallet wallet = found.get();
            UUID orderId = order.delivery().orderId();
            OrderPayment payment = wallets.paymentOf(orderId, order.customerId());
            Holding holding = wallets.lockHolding(order.customerId(), order.symbol(), order.compoundSlug())
                    .orElseGet(() -> Holding.empty(order.symbol(), order.compoundSlug(), order.productLabel()));

            if (!wallet.receiveAssets(payment, holding, order.grams(), order.totalPrice())) {
                return false;
            }
            holding.relabel(order.productLabel());
            wallets.saveHolding(order.customerId(), holding);
            wallets.markAssetsCredited(orderId, order.customerId());
            return true;
        });
    }

    /** Balance and last change, opening the wallet with the welcome grant on the first call. */
    public WalletView walletOf(UUID userId) {
        return tx.execute(status -> wallets.view(userId).orElseGet(() -> {
            wallets.lockOrOpen(userId, welcomeGrant);
            return wallets.view(userId).orElseThrow();
        }));
    }

    /**
     * Removes everything stored for a deleted account and returns the row count. Safe to repeat: identity-service
     * announces a deletion twice, and the second time removes the wallet that a request of the owner, already on
     * its way at the first, may have opened again.
     */
    public int eraseAccount(EraseAccount account) {
        return tx.execute(status -> wallets.erase(account.userId()));
    }

    public List<Holding> holdingsOf(UUID userId) {
        return wallets.holdings(userId);
    }

    /**
     * One page of the user's ledger, newest first: at most {@code limit} lines after {@code before} (null for
     * the first page). Reads only; unlike {@link #walletOf} it does not open a wallet.
     */
    public LedgerPage ledgerOf(UUID userId, LedgerPage.Cursor before, int limit) {
        // One line more than asked for tells whether an older page exists, without a second COUNT query.
        List<LedgerPage.Line> lines = wallets.ledger(userId, before, limit + 1);
        if (lines.size() <= limit) {
            return new LedgerPage(lines, null);
        }
        List<LedgerPage.Line> page = List.copyOf(lines.subList(0, limit));
        LedgerPage.Line last = page.getLast();
        return new LedgerPage(page, new LedgerPage.Cursor(last.createdAt(), last.id()));
    }

    private void queueSagaReply(UUID orderId, ChargeOutcome outcome) {
        Map<String, Object> reply = new LinkedHashMap<>();
        reply.put("orderId", orderId.toString());
        String refusal = switch (outcome) {
            // A duplicate means the order was already charged, so the saga can safely move on.
            case CHARGED, ALREADY_CHARGED -> null;
            case INSUFFICIENT_FUNDS -> INSUFFICIENT_FUNDS_REASON;
            case OVER_LIMIT -> CREDIT_LIMIT_REASON.formatted(plain(creditLimit));
            case ORDER_CANCELLED -> ORDER_CANCELLED_REASON;
            case NO_WALLET -> NO_WALLET_REASON;
        };
        if (refusal == null) {
            outbox.add("PaymentProcessedEvent", reply);
        } else {
            reply.put("reason", refusal);
            outbox.add("PaymentFailedEvent", reply);
        }
    }

    /** "50000", not "50000.0000": the text order-service writes for the same rule. */
    private static String plain(Money amount) {
        return amount.amount().stripTrailingZeros().toPlainString();
    }
}
