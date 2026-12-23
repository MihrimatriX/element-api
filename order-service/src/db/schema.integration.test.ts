import "../testing/quiet.js";
import assert from "node:assert/strict";
import { after, describe, it } from "node:test";
import type pg from "pg";
import { orderFacts } from "../testing/orders.js";
import { startTestDatabase, waitForLockWaiters } from "../testing/postgres.js";
import { findOrder } from "./orderRow.js";
import { createPool } from "./pool.js";
import { initDb } from "./schema.js";

const database = await startTestDatabase();

describe("initDb", { skip: !database && "needs Docker or DATABASE_URL" }, () => {
  if (!database) return;
  const pool = createPool(database.url);
  after(async () => {
    await pool.end();
    await database.close();
  });

  it("lets instances that start together on an empty database wait for each other", async () => {
    await Promise.all(Array.from({ length: 5 }, () => initDb(pool)));
    const tables = await pool.query(
      "SELECT table_name FROM information_schema.tables WHERE table_schema = current_schema() ORDER BY 1",
    );
    assert.deepEqual(tables.rows.map((row) => row.table_name), [
      "deleted_customers",
      "orders",
      "outbox_messages",
      "processed_messages",
      "saga_state",
    ]);
  });

  describe("while it deletes expired rows", () => {
    /** Holds the deletion up for as long as `look` takes, the way a million expired rows would. */
    const duringDeletion = async (instances: number, look: (observer: pg.PoolClient) => Promise<void>) => {
      await pool.query(
        `INSERT INTO outbox_messages (id, message_type, payload, route, route_target, published_at)
         VALUES (gen_random_uuid(), 'OrderCompletedEvent', '{}', 'exchange', '', NOW() - INTERVAL '8 days')`,
      );
      const [blocker, observer] = [await pool.connect(), await pool.connect()];
      try {
        await blocker.query("BEGIN");
        await blocker.query("SELECT 1 FROM outbox_messages FOR UPDATE");
        const starting = Promise.all(Array.from({ length: instances }, () => initDb(pool)));
        await waitForLockWaiters(pool, instances);
        await look(observer).finally(() => blocker.query("COMMIT"));
        await starting;
      } finally {
        blocker.release(true);
        observer.release(true);
      }
      assert.equal((await pool.query("SELECT 1 FROM outbox_messages")).rowCount, 0);
    };

    it("lets a running instance read orders", () =>
      duringDeletion(1, async (observer) => {
        await observer.query("SET lock_timeout = '500ms'");
        await assert.doesNotReject(observer.query("SELECT 1 FROM orders"));
      }));

    it("keeps another starting instance waiting, because two deletions of the same rows can deadlock", () =>
      duringDeletion(2, async (observer) => {
        const waits = await observer.query(
          `SELECT wait_event FROM pg_stat_activity
            WHERE application_name = current_setting('application_name') AND wait_event_type = 'Lock' ORDER BY 1`,
        );
        assert.deepEqual(waits.rows.map((row) => row.wait_event), ["advisory", "transactionid"]);
      }));
  });

  it("notes the accounts whose stopped orders an earlier version left behind", async () => {
    const [left, cancelled] = [orderFacts(), orderFacts()];
    for (const [{ id, customerId }, reason] of [[left, "Account deleted"], [cancelled, "Cancelled by customer"]] as const) {
      await pool.query(
        `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status) VALUES ($1, $2, 'AU', 1, 100, 'Failed')`,
        [id, customerId],
      );
      await pool.query(
        `INSERT INTO saga_state (order_id, customer_id, element_symbol, quantity, total_price, current_state, error_message)
         VALUES ($1, $2, 'AU', 1, 100, 'Failed', $3)`,
        [id, customerId, reason],
      );
    }
    await initDb(pool);
    await initDb(pool);
    const noted = await pool.query("SELECT customer_id FROM deleted_customers");
    assert.deepEqual(noted.rows, [{ customer_id: left.customerId }]);
  });

  it("brings a first-release database up to date and keeps its orders", async () => {
    await pool.query(`
      DROP TABLE saga_state, orders, deleted_customers;
      CREATE TABLE orders (
        id UUID PRIMARY KEY, customer_id UUID NOT NULL, element_symbol VARCHAR(10) NOT NULL,
        quantity NUMERIC(18,4) NOT NULL, total_price NUMERIC(18,4) NOT NULL, status VARCHAR(32) NOT NULL,
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(), compound_formula VARCHAR(32));
      CREATE TABLE saga_state (
        order_id UUID PRIMARY KEY, customer_id UUID NOT NULL, element_symbol VARCHAR(10) NOT NULL,
        quantity NUMERIC(18,4) NOT NULL, total_price NUMERIC(18,4) NOT NULL, current_state VARCHAR(32) NOT NULL,
        error_message TEXT, created_at TIMESTAMPTZ NOT NULL DEFAULT NOW());`);
    const { id, customerId } = orderFacts();
    await pool.query("INSERT INTO orders VALUES ($1, $2, 'AU', 1.5, 151.2, 'Submitted')", [id, customerId]);
    await pool.query("INSERT INTO saga_state VALUES ($1, $2, 'AU', 1.5, 151.2, 'Submitted')", [id, customerId]);

    await initDb(pool);

    const order = await findOrder(pool, id);
    assert.deepEqual([order?.status, String(order?.facts.totalPrice)], ["Submitted", "151.2000"]);
    const added = await pool.query(
      `SELECT column_name, character_maximum_length AS length FROM information_schema.columns
        WHERE table_schema = current_schema() AND column_name IN ('compound_formula', 'deadline_at', 'product_label')
        ORDER BY 1`,
    );
    assert.deepEqual(added.rows, [
      { column_name: "compound_formula", length: 40 },
      { column_name: "deadline_at", length: null },
      { column_name: "product_label", length: 160 },
    ]);
  });
});
