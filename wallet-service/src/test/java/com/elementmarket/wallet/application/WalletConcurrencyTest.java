package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.SellResult.Completed;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.domain.ChargeOutcome;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.PermanentRefusalException;
import com.elementmarket.wallet.domain.SaleOutcome;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import com.elementmarket.wallet.infrastructure.JdbcOutbox;
import com.elementmarket.wallet.infrastructure.JdbcWalletRepository;
import com.elementmarket.wallet.support.PostgresTest;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.RepeatedTest;
import org.junit.jupiter.api.Test;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DriverManagerDataSource;
import tools.jackson.databind.json.JsonMapper;

import java.sql.Connection;
import java.sql.Statement;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Optional;
import java.util.Random;
import java.util.UUID;
import java.util.concurrent.Callable;
import java.util.concurrent.CyclicBarrier;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

import static org.junit.jupiter.api.Assertions.*;

/**
 * Real transactions racing each other on a real PostgreSQL. Everything here holds because each use case takes the
 * wallet row first and only then looks at the order, the holding or the sale key.
 */
class WalletConcurrencyTest extends PostgresTest {

    private static final int THREADS = 8;
    private static ExecutorService pool;

    private WalletService service;
    private DeskService desk;

    @BeforeAll
    static void startPool() {
        pool = Executors.newFixedThreadPool(THREADS);
    }

    @AfterAll
    static void stopPool() {
        pool.shutdownNow();
    }

    @BeforeEach
    void setUp() {
        jdbc.execute("TRUNCATE outbox, processed_messages");
        service = new WalletService(wallets, outbox, tx, LIMIT, GRANT);
        desk = new DeskService(wallets, outbox, priceOf("25"), tx, GRANT);
    }

    @RepeatedTest(5)
    void theWelcomeGrantIsBookedOnceWhenTheFirstCallsArriveTogether() throws Exception {
        UUID user = UUID.randomUUID();

        // The account page and the first order's look at the balance touch a new account at the same moment.
        atOnce(THREADS, i -> service.walletOf(user));

        assertEquals(1, count("ledger WHERE user_id = ? AND kind = 'grant'", user));
        assertEquals(GRANT, Money.of(balanceOf(user)));
    }

    @Test
    void aChargeThatWaitedForAnErasureIsRefusedAndOpensNoWallet() throws Exception {
        UUID user = customer();
        try (Connection erasing = dataSource.getConnection(); Statement sql = erasing.createStatement()) {
            erasing.setAutoCommit(false);
            sql.execute("SELECT 1 FROM wallets WHERE user_id = '" + user + "' FOR UPDATE");
            Future<Optional<ChargeOutcome>> charge =
                    pool.submit(() -> service.chargeOrder(charge(user, UUID.randomUUID(), FE, "10")));
            awaitALockWait();
            sql.execute("DELETE FROM ledger WHERE user_id = '" + user + "'");
            sql.execute("DELETE FROM wallets WHERE user_id = '" + user + "'");
            erasing.commit();

            assertEquals(ChargeOutcome.NO_WALLET, charge.get(10, TimeUnit.SECONDS).orElseThrow());
        }
        assertEquals(0, count("wallets WHERE user_id = ?", user));
        assertEquals(0, count("ledger WHERE user_id = ?", user));
    }

    /**
     * "There is no wallet" has to stay true until the refund is stored. Otherwise the customer could open one, be
     * charged for the order in between and never get the money back, because the refund has already looked.
     */
    @Test
    void nobodyOpensAWalletWhileARefundIsActingOnItsAbsence() throws Exception {
        UUID user = UUID.randomUUID();
        UUID order = UUID.randomUUID();
        List<Future<Optional<ChargeOutcome>>> charge = new ArrayList<>();
        tx.executeWithoutResult(refunding -> {
            assertTrue(wallets.lock(user).isEmpty());
            charge.add(pool.submit(() -> {
                service.walletOf(user);
                return service.chargeOrder(charge(user, order, AU, "40"));
            }));
            assertDoesNotThrow(() -> awaitALockWait());
            wallets.closeWithoutWallet(order);
        });

        assertEquals(ChargeOutcome.ORDER_CANCELLED, charge.getFirst().get(10, TimeUnit.SECONDS).orElseThrow());
        assertEquals(GRANT, Money.of(balanceOf(user)));
        assertEquals(1, count("ledger WHERE user_id = ? AND kind = 'grant'", user));
    }

    /** A sale the owner asked for while the account was being deleted; the second announcement removes this wallet. */
    @Test
    void aSaleThatWaitedForAnErasureFindsAnEmptyNewWallet() throws Exception {
        UUID user = customer();
        try (Connection erasing = dataSource.getConnection(); Statement sql = erasing.createStatement()) {
            erasing.setAutoCommit(false);
            sql.execute("SELECT 1 FROM wallets WHERE user_id = '" + user + "' FOR UPDATE");
            Future<SellResult> sale =
                    pool.submit(() -> desk.sell(new SellGrams(user, AU, Grams.of("1"), null, null)));
            awaitALockWait();
            sql.execute("DELETE FROM ledger WHERE user_id = '" + user + "'");
            sql.execute("DELETE FROM wallets WHERE user_id = '" + user + "'");
            erasing.commit();

            assertEquals(new SellResult.Refused(SaleOutcome.Refusal.NO_HOLDING), sale.get(10, TimeUnit.SECONDS));
        }
        assertEquals(1, count("ledger WHERE user_id = ? AND kind = 'grant'", user));
        assertTrue(service.eraseAccount(new EraseAccount(user)) > 0);
    }

    /** A row nobody can see yet cannot be locked, so the erasure has to compete for the wallet's key instead. */
    @Test
    void anErasureWaitsForTheWalletThatIsBeingOpenedAndRemovesItToo() throws Exception {
        UUID user = UUID.randomUUID();
        try (Connection opening = dataSource.getConnection(); Statement sql = opening.createStatement()) {
            opening.setAutoCommit(false);
            sql.execute("INSERT INTO wallets (user_id, balance_elx) VALUES ('" + user + "', 100)");
            Future<Integer> erased = pool.submit(() -> service.eraseAccount(new EraseAccount(user)));
            awaitALockWait();
            sql.execute("INSERT INTO holdings (user_id, symbol, grams, avg_cost_elx) VALUES ('" + user + "', 'AU', 1, 1)");
            opening.commit();

            assertEquals(2, erased.get(10, TimeUnit.SECONDS), "the wallet and its holding");
        }
        assertEquals(0, count("wallets WHERE user_id = ?", user));
        assertEquals(0, service.eraseAccount(new EraseAccount(user)), "nothing is left, and nothing is counted");
    }

    @RepeatedTest(5)
    void twoRequestsForTheSameOrderChargeItOnce() throws Exception {
        UUID user = customer();
        UUID order = UUID.randomUUID();

        List<ChargeOutcome> outcomes =
                atOnce(4, i -> service.chargeOrder(charge(user, order, AU, "40")).orElseThrow());

        assertEquals(1, Collections.frequency(outcomes, ChargeOutcome.CHARGED));
        assertEquals(3, Collections.frequency(outcomes, ChargeOutcome.ALREADY_CHARGED));
        assertEquals(Money.of("60"), Money.of(balanceOf(user)));
    }

    @RepeatedTest(5)
    void theSameDeliveryOnTwoReplicasIsAppliedOnce() throws Exception {
        UUID user = customer();
        ChargeOrder delivery = charge(user, UUID.randomUUID(), AU, "40");

        List<Optional<ChargeOutcome>> outcomes = atOnce(2, i -> service.chargeOrder(delivery));

        assertEquals(1, outcomes.stream().filter(Optional::isPresent).count());
        assertEquals(1, count("outbox WHERE payload ->> 'orderId' = ?", delivery.delivery().orderId().toString()));
    }

    @RepeatedTest(10)
    void aChargeRacingItsRefundEndsWithTheMoneyBack() throws Exception {
        UUID user = customer();
        UUID order = UUID.randomUUID();

        atOnce(2, i -> {
            if (i == 0) {
                return service.chargeOrder(charge(user, order, AU, "40"));
            }
            service.refundOrder(refund(user, order, AU));
            return null;
        });

        // Either it was charged and then refunded, or the refund closed the order first and nothing was charged.
        assertEquals(GRANT, Money.of(balanceOf(user)));
        assertEquals(ChargeOutcome.ORDER_CANCELLED,
                service.chargeOrder(charge(user, order, AU, "40")).orElseThrow());
    }

    @RepeatedTest(10)
    void anOrderIsDeliveredOrRefundedButNeverBoth() throws Exception {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));

        List<Boolean> succeeded = atOnce(2, i -> {
            try {
                if (i == 0) {
                    service.creditAssets(credit(user, order, AU));
                } else {
                    service.refundOrder(refund(user, order, AU));
                }
                return true;
            } catch (PermanentRefusalException refused) {
                return false;
            }
        });

        assertEquals(1, Collections.frequency(succeeded, true));
        boolean delivered = !service.holdingsOf(user).isEmpty();
        assertEquals(Money.of(delivered ? "60" : "100"), Money.of(balanceOf(user)));
    }

    @RepeatedTest(5)
    void theSameSaleSentManyTimesAtOnceSellsOnce() throws Exception {
        UUID user = customer();
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, AU, "40"));
        service.creditAssets(credit(user, order, AU));
        SellGrams request = new SellGrams(user, AU, Grams.of("1"), null, UUID.randomUUID());

        List<SellResult> answers = atOnce(THREADS, i -> desk.sell(request));

        assertEquals(Collections.nCopies(THREADS,
                new Completed(UnitPrice.of("25"), Money.of("25"), Money.of("85"))), answers);
        assertEquals(1, count("ledger WHERE user_id = ? AND kind = 'sell'", user));
        assertEquals(1, count("outbox WHERE event_type = 'ElementSoldEvent'"));
        assertEquals(Grams.of("1"), service.holdingsOf(user).getFirst().grams());
    }

    @Test
    void useCasesDoNotDependOnTheDefaultIsolationOfTheDatabase() throws Exception {
        DriverManagerDataSource strict = connect(
                POSTGRES.getJdbcUrl() + "&options=-c%20default_transaction_isolation=repeatable%5C%20read");
        JdbcTemplate strictJdbc = new JdbcTemplate(strict);
        assertEquals("repeatable read", strictJdbc.queryForObject("SHOW default_transaction_isolation", String.class));
        WalletService onStrict = new WalletService(new JdbcWalletRepository(strictJdbc),
                new JdbcOutbox(strictJdbc, new JsonMapper()), transactions(strict), LIMIT, GRANT);
        UUID user = UUID.randomUUID();
        onStrict.walletOf(user);

        List<ChargeOutcome> outcomes = atOnce(THREADS,
                i -> onStrict.chargeOrder(charge(user, UUID.randomUUID(), FE, "10")).orElseThrow());

        assertEquals(Collections.nCopies(THREADS, ChargeOutcome.CHARGED), outcomes);
    }

    /**
     * Everything the service does, at once, on a few accounts and orders, deletions included. Whatever the order
     * of events was, each balance must be explained by its ledger and each gram by a delivery or a sale.
     */
    @Test
    void afterAStormEveryBalanceIsTheSumOfItsLedger() throws Exception {
        List<UUID> users = List.of(UUID.randomUUID(), UUID.randomUUID(), UUID.randomUUID());
        List<List<UUID>> orders = users.stream().map(user ->
                List.of(UUID.randomUUID(), UUID.randomUUID(), UUID.randomUUID(), UUID.randomUUID())).toList();

        atOnce(THREADS, thread -> {
            Random dice = new Random(thread); // the choices repeat; how the threads interleave does not
            for (int step = 0; step < 150; step++) {
                int who = dice.nextInt(users.size());
                UUID user = users.get(who);
                UUID order = orders.get(who).get(dice.nextInt(4));
                try {
                    switch (dice.nextInt(12)) {
                        case 0, 1, 2 -> service.chargeOrder(charge(user, order, AU, "40"));
                        case 3, 4, 5 -> service.creditAssets(credit(user, order, AU));
                        case 6 -> service.refundOrder(refund(user, order, AU));
                        case 7, 8, 9 -> desk.sell(new SellGrams(user, AU, Grams.of("0.5"), null, null));
                        case 10 -> service.walletOf(user);
                        default -> {
                            if (dice.nextInt(4) == 0) {
                                service.eraseAccount(new EraseAccount(user));
                            }
                        }
                    }
                } catch (PermanentRefusalException refused) {
                    // Assets for an unpaid order or a refund of a delivered one: refused, and rolled back.
                }
            }
            return null;
        });

        for (UUID user : users) {
            service.walletOf(user);
            assertEquals(0, count("""
                    wallets w WHERE user_id = ? AND balance_elx <>
                      (SELECT sum(CASE kind WHEN 'buy' THEN -elx ELSE elx END) FROM ledger WHERE user_id = w.user_id)
                    """, user), "balance and ledger disagree");
            assertEquals(1, count("ledger WHERE user_id = ? AND kind = 'grant'", user));
            assertEquals(0, count("""
                    (SELECT 2 * (SELECT count(*) FROM asset_credits WHERE user_id = ?)
                          - COALESCE((SELECT sum(grams) FROM ledger WHERE user_id = ? AND kind = 'sell'), 0)
                          - COALESCE((SELECT sum(grams) FROM holdings WHERE user_id = ?), 0) AS missing) g
                    WHERE missing <> 0
                    """, user, user, user), "grams appeared or disappeared");
        }
        assertEquals(0, count("asset_credits c JOIN ledger l ON l.order_id = c.order_id AND l.kind = 'refund'"),
                "an order was delivered and refunded");
    }

    private UUID customer() {
        UUID user = UUID.randomUUID();
        service.walletOf(user);
        return user;
    }

    /** Runs the task on that many threads, released together, and returns what each one answered. */
    private static <T> List<T> atOnce(int threads, ThrowingTask<T> task) throws Exception {
        CyclicBarrier start = new CyclicBarrier(threads);
        List<Callable<T>> calls = new ArrayList<>();
        for (int i = 0; i < threads; i++) {
            int index = i;
            calls.add(() -> {
                start.await(10, TimeUnit.SECONDS);
                return task.run(index);
            });
        }
        List<T> answers = new ArrayList<>();
        for (Future<T> answer : pool.invokeAll(calls, 60, TimeUnit.SECONDS)) {
            answers.add(answer.get());
        }
        return answers;
    }

    @FunctionalInterface
    private interface ThrowingTask<T> {
        T run(int index) throws Exception;
    }

    private static Market priceOf(String bid) {
        return new Market() {
            @Override
            public Optional<UnitPrice> bidFor(Symbol symbol) {
                return Optional.of(UnitPrice.of(bid));
            }

            @Override
            public Optional<CompoundOffer> compound(Symbol symbol, String slug) {
                return Optional.empty();
            }
        };
    }
}
