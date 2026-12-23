package com.elementmarket.wallet.infrastructure;

import com.elementmarket.wallet.support.PostgresTest;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.jdbc.core.JdbcTemplate;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

import static org.junit.jupiter.api.Assertions.*;

/** The relay between a real outbox table and a broker that can fail at the worst moment. */
class OutboxRelayIntegrationTest extends PostgresTest {

    @BeforeEach
    void emptyTheOutbox() {
        jdbc.execute("TRUNCATE outbox");
    }

    @Test
    void twoReplicasShareTheRowsAndSendEachOnce() throws Exception {
        for (int i = 0; i < 60; i++) {
            outbox.add("PaymentProcessedEvent", Map.of("orderId", UUID.randomUUID().toString()));
        }
        List<UUID> sent = Collections.synchronizedList(new ArrayList<>());
        CountDownLatch bothHoldARow = new CountDownLatch(2);
        OutboxRelay.Publisher broker = (id, type, json) -> {
            sent.add(id);
            // The first publish of each replica waits for the other one, so they really overlap.
            bothHoldARow.countDown();
            try {
                assertTrue(bothHoldARow.await(10, TimeUnit.SECONDS), "the second replica was blocked by the first");
            } catch (InterruptedException e) {
                throw new IllegalStateException(e);
            }
        };

        try (ExecutorService replicas = Executors.newFixedThreadPool(2)) {
            List<Future<?>> runs = List.of(
                    replicas.submit(() -> new OutboxRelay(jdbc, tx, broker).publishPending()),
                    replicas.submit(() -> new OutboxRelay(jdbc, tx, broker).publishPending()));
            for (Future<?> run : runs) {
                run.get(30, TimeUnit.SECONDS);
            }
        }

        assertEquals(60, sent.size());
        assertEquals(60, new HashSet<>(sent).size(), "no row was sent by both");
        assertEquals(0, count("outbox WHERE published_at IS NULL"));
    }

    @Test
    void aCrashBetweenTheConfirmAndTheMarkSendsTheRowAgainUnderTheSameId() {
        outbox.add("PaymentProcessedEvent", Map.of("orderId", "1"));
        List<UUID> sent = new ArrayList<>();
        OutboxRelay dying = new OutboxRelay(jdbc, tx, (id, type, json) -> {
            sent.add(id); // the broker has it, and then the process loses its database connection
            killTheRelaysConnection();
        });

        assertThrows(RuntimeException.class, dying::publishPending);
        assertEquals(1, count("outbox WHERE published_at IS NULL"), "never marked, so not forgotten");

        new OutboxRelay(jdbc, tx, (id, type, json) -> sent.add(id)).publishPending();

        assertEquals(2, sent.size());
        assertEquals(sent.getFirst(), sent.getLast(), "consumers recognise the repeat by its id");
        assertEquals(0, count("outbox WHERE published_at IS NULL"));
    }

    @Test
    void aRowTheBrokerRefusesHoldsBackTheOnesBehindItSoTheirOrderIsKept() {
        for (String order : List.of("1", "2")) {
            outbox.add("PaymentProcessedEvent", Map.of("orderId", order));
        }
        List<String> sent = new ArrayList<>();
        OutboxRelay relay = new OutboxRelay(jdbc, tx, (id, type, json) -> {
            throw new IllegalStateException("no such exchange");
        });

        relay.poll(); // logs and returns: the next tick tries again

        assertEquals(2, count("outbox WHERE published_at IS NULL"));
        new OutboxRelay(jdbc, tx, (id, type, json) -> sent.add(json)).publishPending();
        assertEquals(List.of("{\"orderId\": \"1\"}", "{\"orderId\": \"2\"}"), sent);
    }

    private static void killTheRelaysConnection() {
        // Over a connection of its own: the shared JdbcTemplate would use the one the relay's transaction holds.
        new JdbcTemplate(connect(POSTGRES.getJdbcUrl())).queryForList("""
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                WHERE pid <> pg_backend_pid() AND state = 'idle in transaction'
                """);
    }
}
