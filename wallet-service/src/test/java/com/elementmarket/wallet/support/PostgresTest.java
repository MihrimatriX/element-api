package com.elementmarket.wallet.support;

import com.elementmarket.wallet.application.Delivery;
import com.elementmarket.wallet.application.Outbox;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.application.WalletRepository;
import com.elementmarket.wallet.config.WalletWiring;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.infrastructure.JdbcOutbox;
import com.elementmarket.wallet.infrastructure.JdbcWalletRepository;
import com.zaxxer.hikari.HikariConfig;
import com.zaxxer.hikari.HikariDataSource;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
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
 * adapters and transaction settings on top of it.
 */
@Testcontainers(disabledWithoutDocker = true)
public abstract class PostgresTest {

    @Container
    protected static final PostgreSQLContainer POSTGRES = new PostgreSQLContainer("postgres:16-alpine");

    protected static final Money LIMIT = Money.of("50000");
    protected static final Money GRANT = Money.of("100");
    protected static final Symbol AU = Symbol.of("AU");
    protected static final Symbol FE = Symbol.of("FE");

    /** Pooled like the service's own; a connection per statement wears out the port forwarding of Docker Desktop. */
    protected static HikariDataSource dataSource;
    protected static JdbcTemplate jdbc;
    protected static TransactionOperations tx;
    protected static WalletRepository wallets;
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
        wallets = new JdbcWalletRepository(jdbc);
        outbox = new JdbcOutbox(jdbc, new JsonMapper());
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
        return new WalletWiring().transactions(new DataSourceTransactionManager(database));
    }

    protected static ChargeOrder charge(UUID user, UUID order, Symbol symbol, String amount) {
        return new ChargeOrder(new Delivery(UUID.randomUUID(), "PaymentRequestedEvent", order),
                user, Money.of(amount), symbol, Grams.of("2"));
    }

    protected static RefundOrder refund(UUID user, UUID order, Symbol symbol) {
        return new RefundOrder(new Delivery(UUID.randomUUID(), "PaymentRefundRequestedEvent", order),
                user, symbol, Grams.of("2"));
    }

    /** Two grams of the plain element for 40 KREDI. */
    protected static CreditAssets credit(UUID user, UUID order, Symbol symbol) {
        return new CreditAssets(new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", order),
                user, symbol, Grams.of("2"), Money.of("40"), Holding.ELEMENTAL, null);
    }

    protected static BigDecimal balanceOf(UUID user) {
        return jdbc.queryForObject("SELECT balance_elx FROM wallets WHERE user_id = ?", BigDecimal.class, user);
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
