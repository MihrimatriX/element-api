package com.elementmarket.inventory.infrastructure;

import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Symbol;
import com.elementmarket.inventory.support.PostgresTest;
import org.junit.jupiter.api.Test;
import org.springframework.dao.DataIntegrityViolationException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DriverManagerDataSource;

import java.sql.Connection;
import java.sql.SQLException;
import java.sql.Statement;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicBoolean;

import static org.junit.jupiter.api.Assertions.*;

/** schema.sql as the last line of defence: what the tables refuse, and what running it again does. */
class InventorySchemaTest extends PostgresTest {

    private static final String ITEM = "INSERT INTO stock_items (symbol, stock_grams, reserved_grams) VALUES (?, ?, ?)";
    private static final String RESERVATION =
            "INSERT INTO stock_reservations (order_id, element_symbol, quantity, status) VALUES (?, ?, ?, ?)";

    @Test
    void theDatabaseRefusesStockAndReservationsTheDomainNeverWrites() {
        jdbc.update(ITEM, "AU", 10, 10);
        assertAll(
                () -> assertRefused("stock_items_never_oversold", ITEM, "FE", 10, 11),
                () -> assertRefused("stock_items_never_oversold", ITEM, "FE", 10, -1),
                () -> assertRefused("stock_items_never_oversold", ITEM, "FE", -1, 0),
                () -> assertRefused("stock_items_pkey", ITEM, "AU", 10, 0),
                () -> assertRefused("stock_reservations_valid", RESERVATION, UUID.randomUUID(), "AU", 1, "Lost"),
                () -> assertRefused("stock_reservations_valid", RESERVATION, UUID.randomUUID(), "AU", -1, "Released"),
                () -> assertRefused("stock_reservations_hold_grams", RESERVATION, UUID.randomUUID(), "AU", 0, "Reserved"),
                () -> assertRefused("stock_reservations_hold_grams", RESERVATION, UUID.randomUUID(), "AU", 0, "Fulfilled"),
                () -> assertRefused("stock_reservations_hold_grams", RESERVATION, UUID.randomUUID(), "AU", 0, "Sold"));
        assertDoesNotThrow(() -> jdbc.update(RESERVATION, UUID.randomUUID(), "?", 0, "Released"), "the tombstone");
    }

    @Test
    void theRulesHoldWhileAnotherInstanceStartsAndRunsTheScriptAgain() throws Exception {
        jdbc.update(ITEM, "CU", 10, 0);
        AtomicBoolean done = new AtomicBoolean();
        try (ExecutorService pool = Executors.newSingleThreadExecutor();
             Connection rogue = dataSource.getConnection(); Statement sql = rogue.createStatement()) {
            Future<Integer> accepted = pool.submit(() -> {
                int rows = 0;
                while (!done.get()) {
                    try {
                        rows += sql.executeUpdate("UPDATE stock_items SET reserved_grams = 11 WHERE symbol = 'CU'");
                    } catch (SQLException refused) {
                        // what the constraint is for
                    }
                }
                return rows;
            });
            for (int i = 0; i < 50; i++) {
                runSchemaScript(dataSource);
            }
            done.set(true);
            assertEquals(0, accepted.get(), "oversold rows written while the script ran");
        }
    }

    @Test
    void aDatabaseFromBeforeTheseRulesStartsAndKeepsItsRows() {
        jdbc.execute("CREATE DATABASE legacy");
        DriverManagerDataSource legacy = connect(POSTGRES.getJdbcUrl().replace("/" + POSTGRES.getDatabaseName(), "/legacy"));
        JdbcTemplate old = new JdbcTemplate(legacy);
        // The tables as the first release created them, holding rows today's rules would refuse.
        old.execute("CREATE TABLE stock_items (symbol VARCHAR(10) PRIMARY KEY, stock_grams NUMERIC(18,4) NOT NULL, reserved_grams NUMERIC(18,4) NOT NULL DEFAULT 0)");
        old.execute("CREATE TABLE stock_reservations (order_id UUID PRIMARY KEY, element_symbol VARCHAR(10) NOT NULL, quantity NUMERIC(18,4) NOT NULL, status VARCHAR(16) NOT NULL, created_at TIMESTAMPTZ NOT NULL DEFAULT NOW())");
        old.update(ITEM, "AU", 90, 10);
        old.update(ITEM, "FE", 5, 9);
        old.update(RESERVATION, UUID.randomUUID(), "AU", 0, "Sold");

        runSchemaScript(legacy);
        runSchemaScript(legacy);

        assertEquals(2, old.queryForObject("SELECT count(*) FROM stock_items", Integer.class));
        assertEquals(1, old.queryForObject("SELECT count(*) FROM stock_reservations", Integer.class));
        assertThrows(DataIntegrityViolationException.class,
                () -> old.update(RESERVATION, UUID.randomUUID(), "AU", 0, "Sold"), "new rows follow the rules");
        assertEquals(Grams.of("80"), new JdbcStockRepository(old).find(Symbol.of("AU")).orElseThrow().available());
    }

    private static void assertRefused(String rule, String sql, Object... row) {
        DataIntegrityViolationException refused =
                assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(sql, row));
        assertTrue(refused.getMessage().contains(rule), () -> "expected " + rule + " but got " + refused.getMessage());
    }
}
