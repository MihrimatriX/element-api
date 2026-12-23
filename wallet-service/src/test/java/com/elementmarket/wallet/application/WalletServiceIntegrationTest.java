package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.SellResult.Completed;
import com.elementmarket.wallet.application.SellResult.KeyReused;
import com.elementmarket.wallet.application.SellResult.Refused;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.domain.ChargeOutcome;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.PermanentRefusalException;
import com.elementmarket.wallet.domain.SaleOutcome.Refusal;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import com.elementmarket.wallet.infrastructure.OutboxRelay;
import com.elementmarket.wallet.support.PostgresTest;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.dao.DataIntegrityViolationException;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.UUID;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

import static org.junit.jupiter.api.Assertions.*;

/**
 * Runs the use cases against a real PostgreSQL to prove what the tests with fakes cannot: ledger, holdings and
 * outbox commit together, the SQL keeps what the domain decided, and a deleted account leaves nothing behind.
 * Races between transactions are in {@link WalletConcurrencyTest}.
 */
class WalletServiceIntegrationTest extends PostgresTest {

    private WalletService service;
    private DeskService desk;

    @BeforeEach
    void setUp() {
        jdbc.execute("TRUNCATE outbox, processed_messages");
        service = new WalletService(wallets, outbox, tx, LIMIT, GRANT);
        desk = new DeskService(wallets, outbox, goldAt25(), tx, GRANT);
    }

    @Test
    void concurrentChargesNeverOverdraw() throws Exception {
        UUID user = customer();
        ExecutorService pool = Executors.newFixedThreadPool(8);
        List<Callable<ChargeOutcome>> charges = new ArrayList<>();
        for (int i = 0; i < 20; i++) {
            charges.add(() -> service.chargeOrder(charge(user, UUID.randomUUID(), FE, "10")).orElseThrow());
        }
        List<ChargeOutcome> outcomes = new ArrayList<>();
        for (Future<ChargeOutcome> outcome : pool.invokeAll(charges)) {
            outcomes.add(outcome.get());
        }
        pool.shutdown();

        assertEquals(10, outcomes.stream().filter(o -> o == ChargeOutcome.CHARGED).count());
        assertEquals(10, outcomes.stream().filter(o -> o == ChargeOutcome.INSUFFICIENT_FUNDS).count());
        assertEquals(0, balanceOf(user).signum());
        assertEquals(10, countOutbox("PaymentProcessedEvent"));
        assertEquals(10, countOutbox("PaymentFailedEvent"));
    }

    @Test
    void aRedeliveredMessageIsAppliedOnce() {
        UUID user = customer();
        ChargeOrder delivery = charge(user, UUID.randomUUID(), FE, "30");
        assertTrue(service.chargeOrder(delivery).isPresent());
        assertTrue(service.chargeOrder(delivery).isEmpty());

        assertEquals(0, new BigDecimal("70").compareTo(balanceOf(user)));
        assertEquals(1, countOutbox("PaymentProcessedEvent"));
    }

    @Test
    void whatOneUserPaidIsNeitherDeliveredNorRefundedToAnother() {
        UUID payer = customer();
        UUID stranger = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(payer, order, FE, "40"));

        assertThrows(PermanentRefusalException.class, () -> service.creditAssets(credit(stranger, order, FE)));
        service.refundOrder(refund(stranger, order, FE));

        assertEquals(List.of(), service.holdingsOf(stranger));
        assertEquals(GRANT, service.walletOf(stranger).balance());
    }

    @Test
    void ledgerAndOutboxCommitOrRollBackTogether() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        Outbox broken = (type, payload) -> { throw new IllegalStateException("outbox down"); };
        WalletService failing = new WalletService(wallets, broken, tx, LIMIT, GRANT);
        ChargeOrder delivery = charge(user, UUID.randomUUID(), FE, "30");

        assertThrows(IllegalStateException.class, () -> failing.chargeOrder(delivery));

        assertEquals(0, new BigDecimal("100").compareTo(balanceOf(user)), "charge rolled back");
        assertEquals(0, jdbc.queryForObject("SELECT count(*) FROM processed_messages", Integer.class),
                "dedupe mark rolled back, so the redelivery is applied");
        assertTrue(service.chargeOrder(delivery).isPresent());
    }

    @Test
    void refundReturnsTheChargeAndAssetsNeedAPaidOrder() {
        UUID user = customer();
        UUID cancelled = UUID.randomUUID();
        service.chargeOrder(charge(user, cancelled, AU, "40"));
        service.refundOrder(refund(user, cancelled, AU));
        assertEquals(0, new BigDecimal("100").compareTo(balanceOf(user)));

        UUID delivered = UUID.randomUUID();
        service.chargeOrder(charge(user, delivered, AU, "40"));
        service.creditAssets(credit(user, delivered, AU));
        assertEquals(Grams.of("2"), service.holdingsOf(user).getFirst().grams());
        assertEquals(Money.of("20"), service.holdingsOf(user).getFirst().averageCost());

        assertThrows(PermanentRefusalException.class, () -> service.creditAssets(credit(user, UUID.randomUUID(), AU)), "unpaid");
        assertThrows(PermanentRefusalException.class, () -> service.creditAssets(credit(user, cancelled, AU)), "refunded");
    }

    @Test
    void theGramsOfAnOrderAreCreditedOnceEvenUnderANewMessageIdAndThenItCannotBeRefunded() {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));
        assertTrue(service.creditAssets(credit(user, order, AU)));
        // processed_messages forgets an id after 30 days and a republished event has a new one.
        assertFalse(service.creditAssets(credit(user, order, AU)));
        assertThrows(PermanentRefusalException.class, () -> service.refundOrder(refund(user, order, AU)));

        assertEquals(Grams.of("2"), service.holdingsOf(user).getFirst().grams());
        assertEquals(0, new BigDecimal("60").compareTo(balanceOf(user)));
    }

    @Test
    void sellCreditsProceedsAndQueuesElementSoldInTheSameTransaction() {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));
        service.creditAssets(credit(user, order, AU));

        assertEquals(new Refused(Refusal.OVER_HOLDING), sell(user, "3", null));
        assertEquals(new Refused(Refusal.NO_HOLDING), sell(UUID.randomUUID(), "1", null));

        assertEquals(new Completed(UnitPrice.of("25"), Money.of("50"), Money.of("110")), sell(user, "2", null));
        assertTrue(service.holdingsOf(user).isEmpty());
        assertEquals(1, countOutbox("ElementSoldEvent"));
    }

    @Test
    void aRetriedSaleWithTheSameKeySellsOnce() {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));
        service.creditAssets(credit(user, order, AU));
        UUID saleKey = UUID.randomUUID();

        SellResult first = sell(user, "1", saleKey);

        assertInstanceOf(Completed.class, first);
        assertEquals(first, sell(user, "1", saleKey));
        assertEquals(new KeyReused(), sell(user, "0.5", saleKey), "the key belongs to the sale of one gram");
        assertEquals(Grams.of("1"), service.holdingsOf(user).getFirst().grams(), "the retry must not sell a second gram");
        assertEquals(1, countOutbox("ElementSoldEvent"));
        // The same key from another account is a different sale, never a clash.
        assertEquals(new Refused(Refusal.NO_HOLDING), sell(UUID.randomUUID(), "1", saleKey));
    }

    @Test
    void theDatabaseRejectsANegativeBalanceEvenIfCodeTriedIt() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        assertThrows(DataIntegrityViolationException.class,
                () -> jdbc.update("UPDATE wallets SET balance_elx = -1 WHERE user_id = ?", user));
    }

    @Test
    void theRelayPublishesEachPendingEventOnceWithItsRowIdAsMessageId() {
        UUID user = customer();
        service.chargeOrder(charge(user, UUID.randomUUID(), FE, "10"));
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

    @Test
    void aDeletedAccountLosesItsWalletHoldingsAndLedgerAndNobodyElseDoes() {
        UUID deleted = customer();
        UUID other = customer();
        for (UUID user : List.of(deleted, other)) {
            UUID order = UUID.randomUUID();
            service.chargeOrder(charge(user, order, AU, "40"));
            service.creditAssets(credit(user, order, AU));
            sell(user, "1", null);
        }
        new OutboxRelay(jdbc, tx, (id, type, json) -> { }).publishPending();
        int rowsOfOther = rowsOf(other);

        // Wallet, one holding, three ledger lines (grant, buy, sell), the delivery mark and the published ElementSoldEvent.
        assertEquals(7, service.eraseAccount(new EraseAccount(deleted)));

        assertEquals(0, rowsOf(deleted));
        assertEquals(rowsOfOther, rowsOf(other));
        assertEquals(0, service.eraseAccount(new EraseAccount(deleted)), "a repeat finds nothing");
    }

    @Test
    void anEventNotYetPublishedStaysInTheOutboxWhenItsAccountIsDeleted() {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));
        service.creditAssets(credit(user, order, AU));
        sell(user, "2", null);

        service.eraseAccount(new EraseAccount(user));

        // inventory-service still has to put the sold grams back on the shelf.
        assertEquals(1, countOutbox("ElementSoldEvent"));
    }

    /** Both announcements of a deletion can be over by then, so nothing would ever remove what is stored here. */
    @Test
    void theOrdersStillOnTheirWayStoreNothingAboutADeletedAccount() {
        UUID user = customer();
        UUID paid = UUID.randomUUID();
        service.chargeOrder(charge(user, paid, AU, "40"));
        service.eraseAccount(new EraseAccount(user));

        // The saga cancels the paid order after the deletion, and says so again under a new message id.
        service.refundOrder(refund(user, paid, AU));
        service.refundOrder(refund(user, paid, AU));
        // It reserves the stock of another order only now, and then a charge comes late for the cancelled one.
        UUID unpaid = UUID.randomUUID();
        service.chargeOrder(charge(user, unpaid, AU, "40"));
        service.chargeOrder(charge(user, paid, AU, "40"));
        // The order was complete just before order-service heard of the deletion.
        assertFalse(service.creditAssets(credit(user, paid, AU)));

        assertEquals(List.of(), tablesNaming(user));
        assertEquals("NO_WALLET", refusalOf(unpaid));
        assertEquals("NO_WALLET", refusalOf(paid));
        assertEquals(1, countOutbox("PaymentProcessedEvent"), "only the charge from before the deletion");
    }

    @Test
    void aRefundForSomebodyWithoutAWalletStillClosesTheOrder() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.refundOrder(refund(user, order, AU));
        assertEquals(List.of(), tablesNaming(user));

        service.walletOf(user);
        service.chargeOrder(charge(user, order, AU, "40"));

        assertEquals("ORDER_CANCELLED", refusalOf(order));
        assertEquals(GRANT, service.walletOf(user).balance());
    }

    /** Only a row older than the constraint can hold this. It must not hold up everybody else's orders either. */
    @Test
    void aBalanceThatIsBelowZeroAlreadyIsRefusedForGood() {
        UUID user = customer();
        jdbc.execute("ALTER TABLE wallets DROP CONSTRAINT wallets_balance_non_negative");
        jdbc.update("UPDATE wallets SET balance_elx = -3 WHERE user_id = ?", user);
        runSchemaScript(dataSource);

        assertThrows(PermanentRefusalException.class,
                () -> service.chargeOrder(charge(user, UUID.randomUUID(), AU, "40")));
        assertTrue(service.eraseAccount(new EraseAccount(user)) > 0, "and the account can still be deleted");
    }

    @Test
    void theLedgerReadsNewestFirstAndPagesWithoutSkippingOrRepeatingALine() {
        UUID user = customer();
        UUID paid = UUID.randomUUID();
        UUID cancelled = UUID.randomUUID();
        UUID neverCharged = UUID.randomUUID();
        service.chargeOrder(charge(user, paid, AU, "40"));
        service.creditAssets(credit(user, paid, AU));
        service.chargeOrder(charge(user, cancelled, FE, "15"));
        service.refundOrder(refund(user, cancelled, FE));
        // A refund for an order that was never charged leaves a zero tombstone, which is not a movement.
        service.refundOrder(refund(user, neverCharged, FE));
        sell(user, "1", null);
        // Somebody else's lines must never show up.
        service.chargeOrder(charge(customer(), UUID.randomUUID(), FE, "10"));
        // Every line in the same microsecond: only the id can order them now, the hardest case for a cursor.
        jdbc.update("UPDATE ledger SET created_at = '2026-11-30T10:00:15.123456Z' WHERE user_id = ?", user);

        List<LedgerPage.Line> all = service.ledgerOf(user, null, 100).lines();
        List<LedgerPage.Line> paged = new ArrayList<>();
        LedgerPage.Cursor cursor = null;
        int pages = 0;
        do {
            LedgerPage page = service.ledgerOf(user, cursor, 2);
            assertTrue(page.lines().size() <= 2);
            paged.addAll(page.lines());
            cursor = page.next();
            pages++;
        } while (cursor != null);

        // grant, buy, buy, refund and sell; the tombstone is left out.
        assertEquals(5, all.size());
        assertEquals(all, paged);
        assertEquals(3, pages, "five lines in pages of two");
        assertEquals(List.of("buy", "buy", "grant", "refund", "sell"),
                all.stream().map(line -> line.kind().column()).sorted().toList());
        assertTrue(all.stream().noneMatch(line -> line.amount().isZero()));
        // The lines add up to the balance: 100 - 40 - 15 + 15 + 25.
        BigDecimal sum = all.stream().map(LedgerPage.Line::delta).reduce(BigDecimal.ZERO, BigDecimal::add);
        assertEquals(0, sum.compareTo(balanceOf(user)));
        assertEquals(0, new BigDecimal("85").compareTo(sum));
    }

    @Test
    void theLedgerIsNewestFirstAndKeepsTheStoredMicrosecond() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        service.chargeOrder(charge(user, UUID.randomUUID(), FE, "10"));
        jdbc.update("UPDATE ledger SET created_at = '2026-11-30T10:00:15.123456Z' WHERE user_id = ? AND kind = 'grant'", user);
        jdbc.update("UPDATE ledger SET created_at = '2026-11-30T10:00:15.123457Z' WHERE user_id = ? AND kind = 'buy'", user);

        LedgerPage first = service.ledgerOf(user, null, 1);
        LedgerPage second = service.ledgerOf(user, first.next(), 1);

        assertEquals("buy", first.lines().getFirst().kind().column());
        assertEquals(Instant.parse("2026-11-30T10:00:15.123457Z"), first.lines().getFirst().createdAt());
        assertEquals("FE", first.lines().getFirst().symbol());
        assertEquals(Grams.of("2"), first.lines().getFirst().grams());
        assertEquals("grant", second.lines().getFirst().kind().column());
        assertNull(second.lines().getFirst().symbol());
        assertNull(second.lines().getFirst().grams());
        assertNull(second.next(), "the oldest line ends the list");
    }

    @Test
    void readingTheLedgerOfAUserWithoutAWalletOpensNone() {
        UUID stranger = UUID.randomUUID();

        LedgerPage page = service.ledgerOf(stranger, null, 50);

        assertTrue(page.lines().isEmpty());
        assertNull(page.next());
        assertEquals(0, rowsOf(stranger));
    }

    /** Somebody who can order: order-service asks for the balance first, and that opens the wallet. */
    private UUID customer() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        return user;
    }

    /** Every table with a row that names the user anywhere, so that a table added later is not forgotten here. */
    private static List<String> tablesNaming(UUID user) {
        return jdbc.queryForList("SELECT tablename FROM pg_tables WHERE schemaname = 'public'", String.class).stream()
                .filter(table -> count("\"" + table + "\" AS t WHERE t::text LIKE ?", "%" + user + "%") > 0)
                .toList();
    }

    /** The reason the saga hears for the order, from the last reply. */
    private static String refusalOf(UUID order) {
        return jdbc.queryForObject(
                "SELECT payload ->> 'reason' FROM outbox WHERE payload ->> 'orderId' = ? ORDER BY created_at DESC LIMIT 1",
                String.class, order.toString());
    }

    private SellResult sell(UUID user, String grams, UUID key) {
        return desk.sell(new SellGrams(user, AU, Grams.of(grams), null, key));
    }

    private static Market goldAt25() {
        return new Market() {
            @Override
            public Optional<UnitPrice> bidFor(Symbol symbol) {
                return Optional.of(UnitPrice.of("25"));
            }

            @Override
            public Optional<CompoundOffer> compound(Symbol symbol, String slug) {
                return Optional.empty();
            }
        };
    }

    /** Rows that name the user: wallet, holdings, ledger, delivery marks and outbox events. */
    private static int rowsOf(UUID user) {
        return jdbc.queryForObject(
                """
                SELECT (SELECT count(*) FROM wallets WHERE user_id = ?)
                     + (SELECT count(*) FROM holdings WHERE user_id = ?)
                     + (SELECT count(*) FROM ledger WHERE user_id = ?)
                     + (SELECT count(*) FROM asset_credits WHERE user_id = ?)
                     + (SELECT count(*) FROM outbox WHERE payload ->> 'customerId' = ?)
                """,
                Integer.class, user, user, user, user, user.toString());
    }

    private static int countOutbox(String eventType) {
        return jdbc.queryForObject("SELECT count(*) FROM outbox WHERE event_type = ?", Integer.class, eventType);
    }
}
