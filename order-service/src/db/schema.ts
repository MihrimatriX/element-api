import type pg from "pg";
import { ACCOUNT_DELETED_REASON } from "../domain/order.js";
import { FINISHED_STATUSES, WAITING_STATUSES } from "../domain/sagaTransitions.js";
import { inTransaction } from "./pool.js";

const STATUS_LIST = [...WAITING_STATUSES, ...FINISHED_STATUSES].map((status) => `'${status}'`).join(", ");

/** Any fixed number: the name of the schema upgrade among this database's advisory locks. */
const SCHEMA_UPGRADE = 5004;

/**
 * Creates or upgrades the service's tables and indexes at startup, in one transaction: a failed upgrade
 * leaves the old schema, and instances that start together take turns. Every statement is idempotent, so it
 * runs on each boot. `orders` is altered before `saga_state`, the order in which the use cases lock them.
 * ALTER TABLE keeps even the readers of a running instance out until the commit, so the work that grows with
 * the number of rows has a transaction of its own afterwards.
 */
export async function initDb(pool: pg.Pool): Promise<void> {
  await inTurn(pool, async (client) => {
    await createTables(client);
    await addLaterColumns(client);
    await addConstraints(client);
    await createIndexes(client);
  });
  await inTurn(pool, async (client) => {
    await deleteExpiredRows(client);
    await noteEarlierDeletions(client);
  });
}

/** One transaction that only one starting instance at a time can be in. */
function inTurn(pool: pg.Pool, work: (client: pg.PoolClient) => Promise<void>): Promise<void> {
  return inTransaction(pool, async (client) => {
    await client.query("SELECT pg_advisory_xact_lock($1)", [SCHEMA_UPGRADE]);
    await work(client);
  });
}

async function createTables(client: pg.PoolClient): Promise<void> {
  await client.query(`
    CREATE TABLE IF NOT EXISTS orders (
      id UUID PRIMARY KEY,
      customer_id UUID NOT NULL,
      element_symbol VARCHAR(10) NOT NULL,
      quantity NUMERIC(18,4) NOT NULL,
      total_price NUMERIC(18,4) NOT NULL,
      status VARCHAR(32) NOT NULL,
      created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS saga_state (
      order_id UUID PRIMARY KEY,
      customer_id UUID NOT NULL,
      element_symbol VARCHAR(10) NOT NULL,
      quantity NUMERIC(18,4) NOT NULL,
      total_price NUMERIC(18,4) NOT NULL,
      current_state VARCHAR(32) NOT NULL,
      error_message TEXT,
      created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS outbox_messages (
      id UUID PRIMARY KEY,
      message_type VARCHAR(64) NOT NULL,
      payload JSONB NOT NULL,
      route VARCHAR(16) NOT NULL,
      route_target VARCHAR(128) NOT NULL,
      created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
      published_at TIMESTAMPTZ
    );

    CREATE TABLE IF NOT EXISTS processed_messages (
      message_id UUID PRIMARY KEY,
      event_type VARCHAR(64) NOT NULL,
      order_id UUID,
      processed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    -- Deleted accounts that may still have orders here. A row goes when nothing is left to erase.
    CREATE TABLE IF NOT EXISTS deleted_customers (
      customer_id UUID PRIMARY KEY,
      announced_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );
  `);
}

/** Columns added after the first release; existing databases are upgraded in place. */
async function addLaterColumns(client: pg.PoolClient): Promise<void> {
  // Widening a VARCHAR rewrites nothing, and repeating it changes nothing (40 is what compound-service allows).
  await client.query(`
    ALTER TABLE orders ADD COLUMN IF NOT EXISTS tracking_number VARCHAR(64);
    ALTER TABLE orders ADD COLUMN IF NOT EXISTS compound_slug VARCHAR(64);
    ALTER TABLE orders ADD COLUMN IF NOT EXISTS compound_formula VARCHAR(40);
    ALTER TABLE orders ALTER COLUMN compound_formula TYPE VARCHAR(40);
    ALTER TABLE orders ADD COLUMN IF NOT EXISTS product_label VARCHAR(160);
    ALTER TABLE saga_state ADD COLUMN IF NOT EXISTS deadline_at TIMESTAMPTZ;
    ALTER TABLE saga_state ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW();
  `);
}

/**
 * The database guards the order rules too: a real quantity and total, a known status, and a saga that
 * belongs to an order and ends with it. The credit limit is not repeated here: it is a setting, and a CHECK
 * also runs on updates, so an order from before a lower limit could no longer be failed.
 */
async function addConstraints(client: pg.PoolClient): Promise<void> {
  await addConstraint(client, "orders", "orders_valid",
    `CHECK (quantity > 0 AND total_price > 0 AND status IN (${STATUS_LIST}))`);
  await addConstraint(client, "saga_state", "saga_state_valid", `CHECK (current_state IN (${STATUS_LIST}))`);
  await addConstraint(client, "saga_state", "saga_state_order",
    "FOREIGN KEY (order_id) REFERENCES orders (id) ON DELETE CASCADE");
}

/** Partial indexes for the two background workers (outbox dispatcher, timeout sweeper) and the customer-read index. */
async function createIndexes(client: pg.PoolClient): Promise<void> {
  await client.query(`
    CREATE INDEX IF NOT EXISTS idx_outbox_unpublished ON outbox_messages (created_at)
      WHERE published_at IS NULL;

    CREATE INDEX IF NOT EXISTS idx_saga_deadline ON saga_state (deadline_at)
      WHERE deadline_at IS NOT NULL;

    -- Every customer read (list, search, stats) filters on customer_id; without this each is a full scan.
    CREATE INDEX IF NOT EXISTS idx_orders_customer_created ON orders (customer_id, created_at DESC);
  `);
}

/**
 * Retention: dedupe marks only matter while a redelivery is possible; published outbox rows are history.
 * Runs per boot only (every deploy restarts). Move it to the sweeper if uptime gets long.
 */
async function deleteExpiredRows(client: pg.PoolClient): Promise<void> {
  await client.query(`
    DELETE FROM processed_messages WHERE processed_at < NOW() - INTERVAL '30 days';
    DELETE FROM outbox_messages WHERE published_at < NOW() - INTERVAL '7 days';
  `);
}

/** An instance from before deleted_customers may have left the orders it stopped for a deleted account behind. */
async function noteEarlierDeletions(client: pg.PoolClient): Promise<void> {
  await client.query(
    `INSERT INTO deleted_customers (customer_id)
     SELECT DISTINCT customer_id FROM saga_state WHERE error_message = $1
     ON CONFLICT DO NOTHING`,
    [ACCOUNT_DELETED_REASON],
  );
}

/**
 * Adds a constraint once. NOT VALID checks new writes only, so a legacy row cannot stop startup;
 * the regclass lookup follows search_path, so it stays in this schema.
 */
async function addConstraint(client: pg.PoolClient, table: string, name: string, rule: string): Promise<void> {
  await client.query(`
    DO $$ BEGIN
      IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = '${table}'::regclass AND conname = '${name}') THEN
        ALTER TABLE ${table} ADD CONSTRAINT ${name} ${rule} NOT VALID;
      END IF;
    END $$;
  `);
}
