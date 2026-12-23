package com.elementmarket.inventory.application;

import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.ReserveOutcome;
import com.elementmarket.inventory.domain.Symbol;
import com.elementmarket.inventory.infrastructure.JdbcOutbox;
import com.elementmarket.inventory.infrastructure.JdbcStockRepository;
import com.elementmarket.inventory.support.PostgresTest;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.RepeatedTest;
import org.junit.jupiter.api.Test;
import org.springframework.dao.DuplicateKeyException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DriverManagerDataSource;
import tools.jackson.databind.json.JsonMapper;

import java.sql.Connection;
import java.sql.Statement;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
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
 * Real transactions racing each other on a real PostgreSQL. A reservation that exists is locked before its item;
 * for one that does not exist yet the primary key decides who was first, and the loser runs again.
 */
class InventoryConcurrencyTest extends PostgresTest {

    private static final int THREADS = 8;
    private static ExecutorService pool;

    private InventoryService service;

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
        service = new InventoryService(stock, outbox, tx, DEFAULT_STOCK);
    }

    @RepeatedTest(10)
    void twoSubmitsOfOneOrderHoldItsGramsOnce() throws Exception {
        UUID order = UUID.randomUUID();

        List<ReserveOutcome> outcomes = atOnce(4, i -> {
            ReserveStock request = submit(order, "AU", "10");
            return retrying(() -> service.reserveForOrder(request).orElseThrow());
        });

        assertEquals(1, Collections.frequency(outcomes, ReserveOutcome.RESERVED));
        assertEquals(3, Collections.frequency(outcomes, ReserveOutcome.ALREADY_RESERVED));
        assertEquals(Grams.of("10"), Grams.of(reservedOf("AU")));
    }

    @RepeatedTest(10)
    void aReleaseRacingItsSubmitNeverLeavesGramsHeld() throws Exception {
        UUID order = UUID.randomUUID();

        atOnce(2, i -> {
            if (i == 0) {
                ReserveStock request = submit(order, "AU", "10");
                return retrying(() -> service.reserveForOrder(request));
            }
            var request = release(order, "AU");
            return retrying(() -> {
                service.releaseOrder(request);
                return null;
            });
        });

        assertEquals("Released", statusOf(order));
        assertEquals(0, count("stock_items WHERE reserved_grams <> 0"));
    }

    @RepeatedTest(10)
    void aReservationIsReleasedOrFulfilledButNeverBoth() throws Exception {
        UUID order = UUID.randomUUID();
        service.reserveForOrder(submit(order, "AU", "10"));

        atOnce(2, i -> {
            if (i == 0) {
                service.releaseOrder(release(order, "AU"));
            } else {
                service.fulfillOrder(complete(order));
            }
            return null;
        });

        boolean fulfilled = "Fulfilled".equals(statusOf(order));
        assertEquals(Grams.of(fulfilled ? "90" : "100"), Grams.of(stockOf("AU")));
        assertEquals(Grams.ZERO, Grams.of(reservedOf("AU")));
    }

    @RepeatedTest(5)
    void theSameSaleDeliveredTwiceAtOnceComesBackOnce() throws Exception {
        UUID saleId = UUID.randomUUID();

        atOnce(4, i -> {
            var request = sale(saleId, "AU", "2.5");
            return retrying(() -> {
                service.restock(request);
                return null;
            });
        });

        assertEquals(Grams.of("102.5"), Grams.of(stockOf("AU")));
    }

    @Test
    void useCasesDoNotDependOnTheDefaultIsolationOfTheDatabase() throws Exception {
        DriverManagerDataSource strict = connect(
                POSTGRES.getJdbcUrl() + "&options=-c%20default_transaction_isolation=repeatable%5C%20read");
        JdbcTemplate strictJdbc = new JdbcTemplate(strict);
        assertEquals("repeatable read", strictJdbc.queryForObject("SHOW default_transaction_isolation", String.class));
        InventoryService onStrict = new InventoryService(new JdbcStockRepository(strictJdbc),
                new JdbcOutbox(strictJdbc, new JsonMapper()), transactions(strict), DEFAULT_STOCK);
        onStrict.reserveForOrder(submit(UUID.randomUUID(), "AU", "1"));

        List<ReserveOutcome> outcomes = atOnce(THREADS,
                i -> onStrict.reserveForOrder(submit(UUID.randomUUID(), "AU", "1")).orElseThrow());

        assertEquals(Collections.nCopies(THREADS, ReserveOutcome.RESERVED), outcomes);
    }

    /**
     * Everything the service does, at once, on two shelves: orders submitted, cancelled and completed twice over,
     * sales coming back and top-ups in between. Afterwards the shelf must hold exactly what the reservations say.
     */
    @Test
    void afterAStormTheShelfHoldsWhatTheReservationsSay() throws Exception {
        List<String> symbols = List.of("AU", "FE");
        List<UUID> orders = new ArrayList<>();
        for (int i = 0; i < 40; i++) {
            orders.add(UUID.randomUUID());
        }

        atOnce(THREADS, thread -> {
            Random dice = new Random(thread); // the choices repeat; how the threads interleave does not
            for (int step = 0; step < 150; step++) {
                int pick = dice.nextInt(orders.size());
                UUID order = orders.get(pick);
                String symbol = symbols.get(pick % 2);
                int move = dice.nextInt(12);
                retrying(() -> {
                    switch (move) {
                        case 0, 1, 2, 3, 4 -> service.reserveForOrder(submit(order, symbol, "7"));
                        case 5, 6 -> service.releaseOrder(release(order, symbol));
                        case 7, 8 -> service.fulfillOrder(complete(order));
                        case 9, 10 -> service.restock(sale(UUID.randomUUID(), symbol, "0.5"));
                        default -> service.topUpStock();
                    }
                    return null;
                });
            }
            return null;
        });

        for (String symbol : symbols) {
            assertEquals(0, count("""
                    stock_items i WHERE symbol = ? AND reserved_grams <>
                      (SELECT COALESCE(sum(quantity), 0) FROM stock_reservations
                       WHERE element_symbol = i.symbol AND status = 'Reserved')
                    """, symbol), "reserved grams and open reservations disagree");
            // Every change was announced with a version of its own, so no update was lost.
            assertEquals(0, count("""
                    stock_items i WHERE symbol = ? AND version <>
                      (SELECT count(DISTINCT level ->> 'version')
                       FROM outbox, jsonb_array_elements(payload -> 'items') AS level
                       WHERE event_type = 'StockLevelsChangedEvent' AND level ->> 'symbol' = i.symbol)
                    """, symbol), "a stock change was lost or announced twice");
        }
    }

    /** Every replica runs the weekly top-up at the same minute; locking in one order keeps them from deadlocking. */
    @Test
    void theTopUpLocksInSymbolOrderAndSeesWhatItWaitedFor() throws Exception {
        jdbc.update("INSERT INTO stock_items (symbol, stock_grams) VALUES ('ZN', 1), ('AU', 2), ('FE', 3)");
        try (Connection restocking = dataSource.getConnection(); Statement sql = restocking.createStatement()) {
            restocking.setAutoCommit(false);
            sql.execute("UPDATE stock_items SET stock_grams = 150 WHERE symbol = 'FE'");
            Future<Integer> raised = pool.submit(() -> service.topUpStock());
            awaitALockWait();
            assertEquals(List.of("ZN"), tx.execute(status -> jdbc.queryForList(
                    "SELECT symbol FROM stock_items FOR UPDATE SKIP LOCKED", String.class)), "AU is held, ZN not yet");
            restocking.commit();
            assertEquals(2, raised.get(10, TimeUnit.SECONDS), "iron was refilled in the meantime");
        }
        assertEquals(Grams.of("150"), service.stockOf(Symbol.of("FE")).stock());
        assertEquals(DEFAULT_STOCK, service.stockOf(Symbol.of("ZN")).stock());
    }

    /** What the listener does with a failure: run the same delivery again. Only the primary key may cause one. */
    private static <T> T retrying(Callable<T> useCase) throws Exception {
        for (int attempt = 1; ; attempt++) {
            try {
                return useCase.call();
            } catch (DuplicateKeyException somebodyWasFirst) {
                assertTrue(attempt < 5, "still losing after five attempts");
            }
        }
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
}
