package com.elementmarket.inventory.support;

import com.elementmarket.inventory.application.Delivery;
import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.application.Outbox;
import com.elementmarket.inventory.application.StockRepository;
import com.elementmarket.inventory.config.InventoryWiring;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.Symbol;
import com.elementmarket.inventory.infrastructure.JdbcOutbox;
import com.elementmarket.inventory.infrastructure.JdbcStockRepository;
import com.zaxxer.hikari.HikariConfig;
import com.zaxxer.hikari.HikariDataSource;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.BeforeEach;
import org.springframework.core.io.ClassPathResource;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DataSourceTransactionManager;
import org.springframework.jdbc.datasource.DriverManagerDataSource;
import org.springframework.jdbc.datasource.init.ResourceDatabasePopulator;
import org.springframework.transaction.support.TransactionOperations;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import org.testcontainers.postgresql.PostgreSQLContainer;
import tools.jackson.databind.json.JsonMapper;

import javax.sql.DataSource;
import java.math.BigDecimal;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.fail;

/**
 * Base of the tests that need a real PostgreSQL: a database with schema.sql applied, and the production
 * adapters and transaction settings on top of it. Every test starts with empty tables.
 */
@Testcontainers(disabledWithoutDocker = true)
public abstract class PostgresTest {

    @Container
    protected static final PostgreSQLContainer POSTGRES = new PostgreSQLContainer("postgres:16-alpine");

    protected static final Grams DEFAULT_STOCK = Grams.of("100");

    /** Pooled like the service's own; a connection per statement wears out the port forwarding of Docker Desktop. */
    protected static HikariDataSource dataSource;
    protected static JdbcTemplate jdbc;
    protected static TransactionOperations tx;
    protected static StockRepository stock;
    protected static Outbox outbox;

    @BeforeAll
    static void openDatabase() {
        HikariConfig pool = new HikariConfig();
        pool.setDataSource(connect(POSTGRES.getJdbcUrl()));
        pool.setMaximumPoolSize(16);
        dataSource = new HikariDataSource(pool);
        runSchemaScript(dataSource);
        jdbc = new JdbcTemplate(dataSource);
        tx = transactions(dataSource);
        stock = new JdbcStockRepository(jdbc);
        outbox = new JdbcOutbox(jdbc, new JsonMapper());
    }

    @BeforeEach
    void emptyTheTables() {
        jdbc.execute("TRUNCATE stock_items, stock_reservations, outbox, processed_messages");
    }

    @AfterAll
    static void closeDatabase() {
        dataSource.close();
    }

    protected static DriverManagerDataSource connect(String url) {
        return new DriverManagerDataSource(url, POSTGRES.getUsername(), POSTGRES.getPassword());
    }

    protected static void runSchemaScript(DataSource database) {
        new ResourceDatabasePopulator(new ClassPathResource("schema.sql")).execute(database);
    }

    /** The bean the service runs with, so the isolation level under test is the real one. */
    protected static TransactionOperations transactions(DataSource database) {
        return new InventoryWiring().transactions(new DataSourceTransactionManager(database));
    }

    protected static ReserveStock submit(UUID order, String symbol, String grams) {
        return new ReserveStock(new Delivery(UUID.randomUUID(), "OrderSubmittedEvent", order),
                Symbol.of(symbol), Grams.of(grams));
    }

    protected static ReleaseStock release(UUID order, String symbol) {
        return new ReleaseStock(new Delivery(UUID.randomUUID(), "OrderStockReleaseEvent", order), Symbol.of(symbol));
    }

    protected static FulfillOrder complete(UUID order) {
        return new FulfillOrder(new Delivery(UUID.randomUUID(), "OrderCompletedEvent", order));
    }

    protected static RestockSale sale(UUID saleId, String symbol, String grams) {
        return new RestockSale(new Delivery(UUID.randomUUID(), "ElementSoldEvent", null),
                saleId, Symbol.of(symbol), Grams.of(grams));
    }

    /** A row older than the stock_items_never_oversold constraint, which only looks at what is written today. */
    protected static void storeBrokenShelf(String symbol, String stockGrams, String reservedGrams) {
        jdbc.execute("ALTER TABLE stock_items DROP CONSTRAINT stock_items_never_oversold");
        jdbc.update("INSERT INTO stock_items (symbol, stock_grams, reserved_grams) VALUES (?, ?::numeric, ?::numeric)",
                symbol, stockGrams, reservedGrams);
        runSchemaScript(dataSource);
    }

    protected static BigDecimal stockOf(String symbol) {
        return jdbc.queryForObject("SELECT stock_grams FROM stock_items WHERE symbol = ?", BigDecimal.class, symbol);
    }

    protected static BigDecimal reservedOf(String symbol) {
        return jdbc.queryForObject("SELECT reserved_grams FROM stock_items WHERE symbol = ?", BigDecimal.class, symbol);
    }

    protected static String statusOf(UUID id) {
        return jdbc.queryForObject("SELECT status FROM stock_reservations WHERE order_id = ?", String.class, id);
    }

    protected static int count(String sql, Object... parameters) {
        return jdbc.queryForObject("SELECT count(*) FROM " + sql, Integer.class, parameters);
    }

    /** Returns once some transaction waits for another one, so a test can go on at exactly that moment. */
    protected static void awaitALockWait() throws InterruptedException {
        for (int i = 0; i < 500; i++) {
            if (count("pg_stat_activity WHERE wait_event_type = 'Lock'") > 0) {
                return;
            }
            Thread.sleep(20);
        }
        fail("nobody waited for the lock");
    }
}
