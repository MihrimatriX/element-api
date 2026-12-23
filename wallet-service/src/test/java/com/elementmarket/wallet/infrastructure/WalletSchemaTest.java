package com.elementmarket.wallet.infrastructure;

import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.PermanentRefusalException;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.support.PostgresTest;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.core.io.ClassPathResource;
import org.springframework.dao.DataIntegrityViolationException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.jdbc.datasource.DriverManagerDataSource;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.sql.Connection;
import java.sql.SQLException;
import java.sql.Statement;
import java.time.Duration;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import static org.junit.jupiter.api.Assertions.*;

/** schema.sql as the last line of defence: what the tables refuse, and what running it again does. */
class WalletSchemaTest extends PostgresTest {

    private static final String LEDGER_LINE = """
            INSERT INTO ledger (id, user_id, kind, elx, symbol, grams, order_id)
            VALUES (gen_random_uuid(), ?, ?, ?, ?, ?, ?)
            """;

    private UUID user;

    @BeforeEach
    void openAWallet() {
        user = UUID.randomUUID();
        new WalletService(wallets, outbox, tx, LIMIT, GRANT).walletOf(user);
    }

    @Test
    void theDatabaseRefusesLedgerLinesTheDomainNeverWrites() {
        UUID order = UUID.randomUUID();
        jdbc.update(LEDGER_LINE, user, "buy", 5, "AU", 1, order);
        assertAll(
                () -> assertRefused("ledger_entry_valid", user, "transfer", 5, "AU", 1, null),
                () -> assertRefused("ledger_entry_shape", user, "buy", 0, "AU", 1, UUID.randomUUID()),
                () -> assertRefused("ledger_entry_shape", user, "buy", 5, "AU", 1, null),
                () -> assertRefused("ledger_entry_shape", user, "refund", 5, "AU", 1, null),
                () -> assertRefused("ledger_entry_shape", user, "sell", 5, "AU", 1, UUID.randomUUID()),
                () -> assertRefused("ledger_entry_shape", user, "sell", 0, "AU", 1, null),
                () -> assertRefused("ledger_entry_shape", user, "sell", 5, null, 1, null),
                () -> assertRefused("ledger_entry_shape", user, "sell", 5, "AU", null, null),
                () -> assertRefused("ledger_buy_order", user, "buy", 5, "AU", 1, order),
                () -> assertRefused("ledger_grant_user", user, "grant", 100, null, null, null),
                () -> assertRefused("ledger_wallet", UUID.randomUUID(), "grant", 100, null, null, null));
        assertDoesNotThrow(() -> jdbc.update(LEDGER_LINE, user, "refund", 0, null, 0, order), "the tombstone");
    }

    @Test
    void theDatabaseRefusesHoldingsAndDeliveriesOfNobodyAndASecondDelivery() {
        String credit = "INSERT INTO asset_credits (order_id, user_id) VALUES (?, ?)";
        UUID order = UUID.randomUUID();
        jdbc.update(credit, order, user);
        assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(credit, order, user));
        assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(credit, UUID.randomUUID(), UUID.randomUUID()));
        String holding = "INSERT INTO holdings (user_id, symbol, grams, avg_cost_elx) VALUES (?, 'AU', ?, 1)";
        assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(holding, UUID.randomUUID(), 1));
        assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(holding, user, -1));
    }

    @Test
    void theRulesHoldWhileAnotherInstanceStartsAndRunsTheScriptAgain() throws Exception {
        AtomicBoolean done = new AtomicBoolean();
        try (ExecutorService pool = Executors.newSingleThreadExecutor();
             Connection rogue = dataSource.getConnection(); Statement sql = rogue.createStatement()) {
            Future<Integer> accepted = pool.submit(() -> {
                int rows = 0;
                while (!done.get()) {
                    try {
                        rows += sql.executeUpdate("UPDATE wallets SET balance_elx = -1 WHERE user_id = '" + user + "'");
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
            assertEquals(0, accepted.get(), "negative balances written while the script ran");
        }
    }

    @Test
    void aDatabaseFromBeforeTheseRulesStartsAndKeepsItsRows() {
        jdbc.execute("CREATE DATABASE legacy");
        DriverManagerDataSource legacy = connect(POSTGRES.getJdbcUrl().replace("/" + POSTGRES.getDatabaseName(), "/legacy"));
        JdbcTemplate old = new JdbcTemplate(legacy);
        // The tables as the first release created them, holding rows today's rules would refuse.
        old.execute("CREATE TABLE wallets (user_id UUID PRIMARY KEY, balance_elx NUMERIC(18,4) NOT NULL, updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW())");
        old.execute("CREATE TABLE holdings (user_id UUID NOT NULL, symbol VARCHAR(10) NOT NULL, grams NUMERIC(18,4) NOT NULL, avg_cost_elx NUMERIC(18,4) NOT NULL, compound_slug VARCHAR(64) NOT NULL DEFAULT 'elemental', product_label VARCHAR(160), PRIMARY KEY (user_id, symbol, compound_slug))");
        old.execute("CREATE TABLE ledger (id UUID PRIMARY KEY, user_id UUID NOT NULL, kind VARCHAR(16) NOT NULL, elx NUMERIC(18,4) NOT NULL, symbol VARCHAR(10), grams NUMERIC(18,4), order_id UUID, compound_slug VARCHAR(64) NOT NULL DEFAULT 'elemental', created_at TIMESTAMPTZ NOT NULL DEFAULT NOW())");
        UUID owner = UUID.randomUUID();
        old.update("INSERT INTO wallets (user_id, balance_elx) VALUES (?, 100), (?, -3)", owner, UUID.randomUUID());
        old.update("INSERT INTO holdings (user_id, symbol, grams, avg_cost_elx) VALUES (?, 'AU', 1, 5)", UUID.randomUUID());
        old.update(LEDGER_LINE, owner, "grant", 50, null, null, null);
        old.update(LEDGER_LINE, owner, "grant", 50, null, null, null);
        old.update(LEDGER_LINE, UUID.randomUUID(), "sell", 0, null, null, null);

        runSchemaScript(legacy);
        runSchemaScript(legacy);

        assertEquals(2, old.queryForObject("SELECT count(*) FROM wallets", Integer.class));
        assertEquals(3, old.queryForObject("SELECT count(*) FROM ledger", Integer.class));
        assertThrows(DataIntegrityViolationException.class,
                () -> old.update(LEDGER_LINE, owner, "sell", 0, null, null, null), "new rows follow the rules");
        assertEquals(0, old.queryForObject(
                "SELECT count(*) FROM pg_indexes WHERE indexname = 'ledger_grant_user'", Integer.class),
                "two grants are already there, so this one index is given up instead of the start");
        assertEquals(Money.of("100"), new JdbcWalletRepository(old).view(owner).orElseThrow().balance());
    }

    /** asset_credits came later than the deliveries, so the script fills it in from the message marks. */
    @Test
    void anOrderDeliveredBeforeDeliveriesWereRecordedIsKnownAsDelivered() {
        WalletService service = new WalletService(wallets, outbox, tx, LIMIT, GRANT);
        Symbol gold = Symbol.of("AU");
        UUID order = UUID.randomUUID();
        service.chargeOrder(charge(user, order, gold, "40"));
        service.creditAssets(credit(user, order, gold));
        UUID erasedOrder = UUID.randomUUID();
        UUID erased = UUID.randomUUID();
        service.walletOf(erased);
        service.chargeOrder(charge(erased, erasedOrder, gold, "40"));
        service.creditAssets(credit(erased, erasedOrder, gold));
        service.eraseAccount(new EraseAccount(erased));
        jdbc.update("DELETE FROM asset_credits"); // how the previous release left the database

        runSchemaScript(dataSource);

        assertFalse(service.creditAssets(credit(user, order, gold)), "the parked delivery, sent again");
        assertEquals(Grams.of("2"), service.holdingsOf(user).getFirst().grams());
        assertThrows(PermanentRefusalException.class, () -> service.refundOrder(refund(user, order, gold)));
        assertEquals(0, count("asset_credits WHERE user_id = ?", erased), "an erased account does not come back");
    }

    /** The first start of this release adds foreign keys to tables the release before it is still writing to. */
    @ParameterizedTest
    @ValueSource(strings = {
        // What the previous release does in one transaction, up to and after the moment the keys are being added.
        "INSERT INTO wallets (user_id, balance_elx) VALUES (:user, 0) ON CONFLICT (user_id) DO NOTHING | "
            + "INSERT INTO holdings (user_id, symbol, grams, avg_cost_elx) VALUES (:user, 'AU', 1, 1); "
            + "UPDATE wallets SET balance_elx = balance_elx - 1 WHERE user_id = :user; "
            + "INSERT INTO ledger (id, user_id, kind, elx) VALUES (gen_random_uuid(), :user, 'sell', 1)",
        "SELECT 1 FROM wallets WHERE user_id = :user FOR UPDATE; DELETE FROM holdings WHERE user_id = :user | "
            + "DELETE FROM ledger WHERE user_id = :user; DELETE FROM wallets WHERE user_id = :user"
    })
    void addingTheForeignKeysWaitsForTheReleaseThatIsStillRunning(String transaction) throws Exception {
        for (String table : List.of("holdings", "ledger", "asset_credits")) {
            jdbc.execute("ALTER TABLE " + table + " DROP CONSTRAINT " + table + "_wallet");
        }
        jdbc.execute("ALTER TABLE ledger DROP CONSTRAINT ledger_entry_shape");
        String[] steps = transaction.replace(":user", "'" + user + "'").split("\\|");
        try (ExecutorService starting = Executors.newSingleThreadExecutor();
             Connection running = dataSource.getConnection(); Statement sql = running.createStatement()) {
            running.setAutoCommit(false);
            sql.execute(steps[0]);
            String block = foreignKeyBlock();
            Future<?> keys = starting.submit(() -> jdbc.execute(block));
            awaitALockWait();
            sql.execute(steps[1]);
            running.commit();
            keys.get(10, TimeUnit.SECONDS);
        } finally {
            runSchemaScript(dataSource);
        }
        assertEquals(3, count("pg_constraint WHERE contype = 'f'"));
    }

    @Test
    void aStuckTransactionFailsTheStartInsteadOfStoppingEveryWalletBehindIt() throws Exception {
        jdbc.execute("ALTER TABLE holdings DROP CONSTRAINT holdings_wallet");
        try (Connection stuck = dataSource.getConnection(); Statement sql = stuck.createStatement()) {
            stuck.setAutoCommit(false);
            sql.execute("SELECT 1 FROM wallets WHERE user_id = '" + user + "' FOR UPDATE");
            Exception gaveUp = assertTimeoutPreemptively(Duration.ofSeconds(8),
                    () -> assertThrows(Exception.class, () -> jdbc.execute(foreignKeyBlock())));
            assertTrue(gaveUp.getMessage().contains("lock timeout"), gaveUp.getMessage());
            stuck.rollback();
        } finally {
            runSchemaScript(dataSource);
        }
        assertEquals(3, count("pg_constraint WHERE contype = 'f'"), "the next start adds what is missing");
    }

    /** During an update, or after going back to it: it knows nothing of asset_credits, which names the wallet too. */
    @Test
    void theReleaseBeforeThisOneCanStillDeleteAnAccount() {
        jdbc.update("INSERT INTO asset_credits (order_id, user_id) VALUES (?, ?)", UUID.randomUUID(), user);

        for (String table : List.of("holdings", "ledger", "wallets")) {
            jdbc.update("DELETE FROM " + table + " WHERE user_id = ?", user);
        }

        assertEquals(0, count("asset_credits WHERE user_id = ?", user));
    }

    @Test
    void anOrderThatWasClosedWithoutAWalletIsForgottenAfterThirtyDays() {
        UUID old = UUID.randomUUID();
        UUID recent = UUID.randomUUID();
        jdbc.update("INSERT INTO closed_orders (order_id, closed_at) VALUES (?, NOW() - INTERVAL '31 days'), (?, NOW() - INTERVAL '29 days')",
                old, recent);

        runSchemaScript(dataSource);

        assertEquals(List.of(recent), jdbc.queryForList("SELECT order_id FROM closed_orders", UUID.class));
    }

    /** The one statement of schema.sql that locks several tables, so that a test can run it at a chosen moment. */
    private static String foreignKeyBlock() throws IOException {
        String script = new ClassPathResource("schema.sql").getContentAsString(StandardCharsets.UTF_8);
        Matcher block = Pattern.compile("DO '\\s+DECLARE child.*?END'", Pattern.DOTALL).matcher(script);
        assertTrue(block.find(), "schema.sql has no such block any more");
        return block.group();
    }

    private static void assertRefused(String rule, Object... line) {
        DataIntegrityViolationException refused =
                assertThrows(DataIntegrityViolationException.class, () -> jdbc.update(LEDGER_LINE, line));
        assertTrue(refused.getMessage().contains(rule), () -> "expected " + rule + " but got " + refused.getMessage());
    }
}
