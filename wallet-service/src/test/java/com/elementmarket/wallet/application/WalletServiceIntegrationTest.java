package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.ChargeOutcome;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.infrastructure.JdbcOutbox;
import com.elementmarket.wallet.infrastructure.JdbcWalletRepository;
import com.elementmarket.wallet.infrastructure.OutboxRelay;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.core.io.ClassPathResource;
import org.springframework.dao.DataIntegrityViolationException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DataSourceTransactionManager;
import org.springframework.jdbc.datasource.DriverManagerDataSource;
import org.springframework.jdbc.datasource.init.ResourceDatabasePopulator;
import org.springframework.transaction.support.TransactionTemplate;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import org.testcontainers.postgresql.PostgreSQLContainer;
import tools.jackson.databind.ObjectMapper;
import tools.jackson.databind.json.JsonMapper;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

import static org.junit.jupiter.api.Assertions.*;

/**
 * Runs the application service against a real Postgres to prove the transaction guarantees the unit tests
 * cannot: row locks under concurrency, ledger + outbox committing together and the CHECK constraints.
 */
@Testcontainers(disabledWithoutDocker = true)
class WalletServiceIntegrationTest {

    @Container
    static final PostgreSQLContainer POSTGRES = new PostgreSQLContainer("postgres:16-alpine");

    private static final Money LIMIT = Money.of("50000");
    private static final Money GRANT = Money.of("100");

    private static JdbcTemplate jdbc;
    private static TransactionTemplate tx;
    private final ObjectMapper mapper = new JsonMapper();
    private WalletService service;

    @BeforeAll
    static void createSchema() {
        DriverManagerDataSource dataSource =
                new DriverManagerDataSource(POSTGRES.getJdbcUrl(), POSTGRES.getUsername(), POSTGRES.getPassword());
        new ResourceDatabasePopulator(new ClassPathResource("schema.sql")).execute(dataSource);
        jdbc = new JdbcTemplate(dataSource);
        tx = new TransactionTemplate(new DataSourceTransactionManager(dataSource));
    }

    @BeforeEach
    void setUp() {
        jdbc.execute("TRUNCATE outbox, processed_messages");
        service = new WalletService(new JdbcWalletRepository(jdbc), new JdbcOutbox(jdbc, mapper), tx, LIMIT, GRANT);
    }

    @Test
    void concurrentChargesNeverOverdraw() throws Exception {
        UUID user = UUID.randomUUID();
        ExecutorService pool = Executors.newFixedThreadPool(8);
        List<Callable<ChargeOutcome>> charges = new ArrayList<>();
        for (int i = 0; i < 20; i++) {
            charges.add(() -> service.chargeOrder(delivery("PaymentRequestedEvent"), user,
                    new BigDecimal("10"), "FE", Grams.of("1")).orElseThrow());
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
        UUID user = UUID.randomUUID();
        Delivery delivery = delivery("PaymentRequestedEvent");
        assertTrue(service.chargeOrder(delivery, user, new BigDecimal("30"), "FE", Grams.of("1")).isPresent());
        assertTrue(service.chargeOrder(delivery, user, new BigDecimal("30"), "FE", Grams.of("1")).isEmpty());

        assertEquals(0, new BigDecimal("70").compareTo(balanceOf(user)));
        assertEquals(1, countOutbox("PaymentProcessedEvent"));
    }

    @Test
    void ledgerAndOutboxCommitOrRollBackTogether() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        Outbox broken = (type, payload) -> { throw new IllegalStateException("outbox down"); };
        WalletService failing = new WalletService(new JdbcWalletRepository(jdbc), broken, tx, LIMIT, GRANT);
        Delivery delivery = delivery("PaymentRequestedEvent");

        assertThrows(IllegalStateException.class,
                () -> failing.chargeOrder(delivery, user, new BigDecimal("30"), "FE", Grams.of("1")));

        assertEquals(0, new BigDecimal("100").compareTo(balanceOf(user)), "charge rolled back");
        assertEquals(0, jdbc.queryForObject("SELECT count(*) FROM processed_messages", Integer.class),
                "dedupe mark rolled back, so the redelivery is applied");
        assertTrue(service.chargeOrder(delivery, user, new BigDecimal("30"), "FE", Grams.of("1")).isPresent());
    }

    @Test
    void refundReturnsTheChargeAndAssetsNeedAPaidOrder() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order), user,
                "AU", Grams.of("2"), Money.of("40"), "elemental", null);
        assertEquals(Grams.of("2"), service.holdingsOf(user).getFirst().grams());
        assertEquals(Money.of("20"), service.holdingsOf(user).getFirst().averageCost());

        service.refundOrder(new Delivery(UUID.randomUUID(), "PaymentRefundRequestedEvent", order), user, "AU", Grams.of("2"));
        assertEquals(0, new BigDecimal("100").compareTo(balanceOf(user)));

        UUID unpaid = UUID.randomUUID();
        assertThrows(IllegalStateException.class, () -> service.creditAssets(
                new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", unpaid), user,
                "AU", Grams.of("1"), Money.of("10"), "elemental", null));
    }

    @Test
    void sellCreditsProceedsAndQueuesElementSoldInTheSameTransaction() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order), user,
                "AU", Grams.of("2"), Money.of("40"), "elemental", null);

        assertEquals("over_holding", service.sell(user, "AU", Grams.of("3"), new BigDecimal("25"), "elemental", null).failure());
        assertEquals("no_holding", service.sell(user, "AG", Grams.of("1"), new BigDecimal("25"), "elemental", null).failure());

        WalletService.SaleResult sale = service.sell(user, "AU", Grams.of("2"), new BigDecimal("25"), "elemental", null);
        assertNull(sale.failure());
        assertEquals(Money.of("50"), sale.proceeds());
        assertEquals(Money.of("110"), sale.balance());
        assertTrue(service.holdingsOf(user).isEmpty());
        assertEquals(1, countOutbox("ElementSoldEvent"));
    }

    @Test
    void aRetriedSaleWithTheSameKeySellsOnce() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order), user,
                "AU", Grams.of("2"), Money.of("40"), "elemental", null);
        UUID saleKey = UUID.randomUUID();

        WalletService.SaleResult first = service.sell(user, "AU", Grams.of("1"), new BigDecimal("25"), "elemental", saleKey);
        WalletService.SaleResult retry = service.sell(user, "AU", Grams.of("1"), new BigDecimal("25"), "elemental", saleKey);

        assertNull(retry.failure());
        assertEquals(first.proceeds(), retry.proceeds());
        assertEquals(first.balance(), retry.balance());
        assertEquals(Grams.of("1"), service.holdingsOf(user).get(0).grams(), "the retry must not sell a second gram");
        assertEquals(1, countOutbox("ElementSoldEvent"));
        // The same key from another account is a different sale, never a clash.
        assertEquals("no_holding", service.sell(
                UUID.randomUUID(), "AU", Grams.of("1"), new BigDecimal("25"), "elemental", saleKey).failure());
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
        UUID user = UUID.randomUUID();
        service.chargeOrder(delivery("PaymentRequestedEvent"), user, new BigDecimal("10"), "FE", Grams.of("1"));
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
        UUID deleted = UUID.randomUUID();
        UUID other = UUID.randomUUID();
        for (UUID user : List.of(deleted, other)) {
            UUID order = UUID.randomUUID();
            service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                    new BigDecimal("40"), "AU", Grams.of("2"));
            service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order), user,
                    "AU", Grams.of("2"), Money.of("40"), "elemental", null);
            service.sell(user, "AU", Grams.of("1"), new BigDecimal("25"), "elemental", null);
        }
        new OutboxRelay(jdbc, tx, (id, type, json) -> { }).publishPending();
        int rowsOfOther = rowsOf(other);

        // Wallet, one holding, three ledger lines (grant, buy, sell) and the published ElementSoldEvent.
        assertEquals(6, service.eraseUser(deleted));

        assertEquals(0, rowsOf(deleted));
        assertEquals(rowsOfOther, rowsOf(other));
        assertEquals(0, service.eraseUser(deleted), "a repeat finds nothing");
    }

    @Test
    void anEventNotYetPublishedStaysInTheOutboxWhenItsAccountIsDeleted() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order), user,
                "AU", Grams.of("2"), Money.of("40"), "elemental", null);
        service.sell(user, "AU", Grams.of("2"), new BigDecimal("25"), "elemental", null);

        service.eraseUser(user);

        // inventory-service still has to put the sold grams back on the shelf.
        assertEquals(1, countOutbox("ElementSoldEvent"));
    }

    @Test
    void anOrderStillInFlightBringsTheWalletBackAndTheSecondAnnouncementRemovesItAgain() {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.eraseUser(user);

        // The saga cancels the order after the deletion; the refund finds no charge and returns nothing.
        service.refundOrder(new Delivery(UUID.randomUUID(), "PaymentRefundRequestedEvent", order), user, "AU", Grams.of("2"));
        assertEquals(0, GRANT.amount().compareTo(balanceOf(user)), "a new wallet with only the welcome grant");

        assertTrue(service.eraseUser(user) > 0);
        assertEquals(0, rowsOf(user));
    }

    @Test
    void theLedgerReadsNewestFirstAndPagesWithoutSkippingOrRepeatingALine() {
        UUID user = UUID.randomUUID();
        UUID paid = UUID.randomUUID();
        UUID cancelled = UUID.randomUUID();
        UUID neverCharged = UUID.randomUUID();
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", paid), user,
                new BigDecimal("40"), "AU", Grams.of("2"));
        service.creditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", paid), user,
                "AU", Grams.of("2"), Money.of("40"), "elemental", null);
        service.chargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", cancelled), user,
                new BigDecimal("15"), "FE", Grams.of("3"));
        service.refundOrder(new Delivery(UUID.randomUUID(), "PaymentRefundRequestedEvent", cancelled), user, "FE", Grams.of("3"));
        // A refund for an order that was never charged leaves a zero tombstone, which is not a movement.
        service.refundOrder(new Delivery(UUID.randomUUID(), "PaymentRefundRequestedEvent", neverCharged), user, "AG", Grams.of("1"));
        service.sell(user, "AU", Grams.of("1"), new BigDecimal("25"), "elemental", null);
        // Somebody else's lines must never show up.
        service.chargeOrder(delivery("PaymentRequestedEvent"), UUID.randomUUID(), new BigDecimal("10"), "FE", Grams.of("1"));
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
        service.chargeOrder(delivery("PaymentRequestedEvent"), user, new BigDecimal("10"), "FE", Grams.of("1"));
        jdbc.update("UPDATE ledger SET created_at = '2026-11-30T10:00:15.123456Z' WHERE user_id = ? AND kind = 'grant'", user);
        jdbc.update("UPDATE ledger SET created_at = '2026-11-30T10:00:15.123457Z' WHERE user_id = ? AND kind = 'buy'", user);

        LedgerPage first = service.ledgerOf(user, null, 1);
        LedgerPage second = service.ledgerOf(user, first.next(), 1);

        assertEquals("buy", first.lines().getFirst().kind().column());
        assertEquals(java.time.Instant.parse("2026-11-30T10:00:15.123457Z"), first.lines().getFirst().createdAt());
        assertEquals("FE", first.lines().getFirst().symbol());
        assertEquals(Grams.of("1"), first.lines().getFirst().grams());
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

    /** Rows that name the user: wallet, holdings, ledger and outbox events. */
    private static int rowsOf(UUID user) {
        return jdbc.queryForObject(
                """
                SELECT (SELECT count(*) FROM wallets WHERE user_id = ?)
                     + (SELECT count(*) FROM holdings WHERE user_id = ?)
                     + (SELECT count(*) FROM ledger WHERE user_id = ?)
                     + (SELECT count(*) FROM outbox WHERE payload ->> 'customerId' = ?)
                """,
                Integer.class, user, user, user, user.toString());
    }

    private static Delivery delivery(String eventType) {
        return new Delivery(UUID.randomUUID(), eventType, UUID.randomUUID());
    }

    private static BigDecimal balanceOf(UUID user) {
        return jdbc.queryForObject("SELECT balance_elx FROM wallets WHERE user_id = ?", BigDecimal.class, user);
    }

    private static int countOutbox(String eventType) {
        return jdbc.queryForObject("SELECT count(*) FROM outbox WHERE event_type = ?", Integer.class, eventType);
    }
}
