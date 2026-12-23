import type pg from "pg";
import type { Delivery, OrderStore, OrderUnitOfWork, OverdueSaga } from "../application/ports.js";
import type { CustomerId, OrderId } from "../domain/ids.js";
import type { Order } from "../domain/order.js";
import { WAITING_STATUSES, type OrderStatus, type WaitingStatus } from "../domain/sagaTransitions.js";
import { integrationEventsOf } from "../contracts/integrationEvents.js";
import { findOrder, orderFromRow, type OrderRow } from "./orderRow.js";
import { enqueueOutboxEvent } from "./outbox.js";
import { inTransaction } from "./pool.js";

/** Seconds a saga may stay in each waiting state; 0 means no deadline. */
export type SagaTimeouts = Readonly<Record<WaitingStatus, number>>;

/** Most orders of deleted accounts erased in one transaction; the next sweep takes the rest. */
const ERASE_BATCH_SIZE = 500;

/** Orders in PostgreSQL. Stores and loads; what may happen to an order is decided by the Order itself. */
export class PgOrderStore implements OrderStore {
  constructor(
    private readonly pool: pg.Pool,
    private readonly timeouts: SagaTimeouts,
  ) {}

  inTransaction<T>(work: (unit: OrderUnitOfWork) => Promise<T>): Promise<T> {
    return inTransaction(this.pool, (client) => work(new PgOrderUnitOfWork(client, this.timeouts)));
  }

  find(orderId: OrderId): Promise<Order | null> {
    return findOrder(this.pool, orderId);
  }

  async findWaiting(customerId: CustomerId): Promise<OrderId[]> {
    const result = await this.pool.query<{ id: OrderId }>(
      `SELECT id FROM orders WHERE customer_id = $1 AND status = ANY($2) ORDER BY created_at`,
      [customerId, WAITING_STATUSES],
    );
    return result.rows.map((row) => row.id);
  }

  async findOverdue(): Promise<OverdueSaga[]> {
    const result = await this.pool.query<OverdueSaga>(
      `SELECT order_id AS "orderId", current_state AS "status" FROM saga_state
        WHERE deadline_at < NOW() AND current_state = ANY($1) ORDER BY deadline_at`,
      [WAITING_STATUSES],
    );
    return result.rows;
  }

  async restartDeadlines(): Promise<number> {
    // Only rows with a deadline: idx_saga_deadline has them, the finished orders are not read.
    const result = await this.pool.query(
      `UPDATE saga_state
          SET deadline_at = NOW() + make_interval(secs => NULLIF(($1::jsonb ->> current_state)::int, 0))
        WHERE deadline_at IS NOT NULL AND current_state = ANY($2)`,
      [JSON.stringify(this.timeouts), WAITING_STATUSES],
    );
    return result.rowCount ?? 0;
  }
}

/** One open transaction. */
class PgOrderUnitOfWork implements OrderUnitOfWork {
  constructor(
    private readonly client: pg.PoolClient,
    private readonly timeouts: SagaTimeouts,
  ) {}

  async add(order: Order): Promise<boolean> {
    const { facts } = order;
    // A concurrent insert of the same id makes this wait for that transaction, then insert nothing.
    const inserted = await this.client.query(
      `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status, compound_slug, compound_formula, product_label, created_at)
       VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
       ON CONFLICT (id) DO NOTHING`,
      [
        facts.id,
        facts.customerId,
        facts.elementSymbol,
        String(facts.quantity),
        String(facts.totalPrice),
        order.status,
        facts.compoundSlug,
        facts.compoundFormula,
        facts.productLabel,
        facts.placedAt,
      ],
    );
    if (!inserted.rowCount) return false;

    await this.client.query(
      `INSERT INTO saga_state (order_id, customer_id, element_symbol, quantity, total_price, current_state, deadline_at)
       SELECT id, customer_id, element_symbol, quantity, total_price, status, NOW() + make_interval(secs => $2)
         FROM orders WHERE id = $1`,
      [facts.id, this.#timeoutOf(order.status)],
    );
    await this.#enqueueEvents(order);
    return true;
  }

  async lock(orderId: OrderId): Promise<Order | null> {
    const result = await this.client.query<OrderRow>(`SELECT * FROM orders WHERE id = $1 FOR UPDATE`, [orderId]);
    return result.rows[0] ? orderFromRow(result.rows[0]) : null;
  }

  async save(order: Order): Promise<void> {
    const { id } = order.facts;
    if (order.statusChanged) {
      await this.client.query(
        `UPDATE orders SET status = $2, tracking_number = $3 WHERE id = $1`,
        [id, order.status, order.trackingNumber],
      );
      await this.client.query(
        `UPDATE saga_state
            SET current_state = $2, error_message = $3, deadline_at = NOW() + make_interval(secs => $4), updated_at = NOW()
          WHERE order_id = $1`,
        [id, order.status, order.failureReason, this.#timeoutOf(order.status)],
      );
    }
    await this.#enqueueEvents(order);
  }

  async recordDelivery(delivery: Delivery, orderId: OrderId): Promise<boolean> {
    const result = await this.client.query(
      `INSERT INTO processed_messages (message_id, event_type, order_id) VALUES ($1, $2, $3)
       ON CONFLICT DO NOTHING`,
      [delivery.messageId, delivery.eventType, orderId],
    );
    return Boolean(result.rowCount);
  }

  async isOverdue(saga: OverdueSaga): Promise<boolean> {
    const result = await this.client.query(
      `SELECT 1 FROM saga_state WHERE order_id = $1 AND current_state = $2 AND deadline_at < NOW()`,
      [saga.orderId, saga.status],
    );
    return Boolean(result.rowCount);
  }

  async noteDeletedAccount(customerId: CustomerId): Promise<void> {
    await this.client.query(
      `INSERT INTO deleted_customers (customer_id) VALUES ($1) ON CONFLICT DO NOTHING`,
      [customerId],
    );
  }

  async eraseDeletedAccounts(settledForSeconds: number): Promise<number> {
    const erased = await this.#eraseSettledOrders(settledForSeconds);
    await this.client.query(
      `DELETE FROM deleted_customers d
        WHERE d.announced_at < NOW() - make_interval(secs => $1)
          AND NOT EXISTS (SELECT 1 FROM orders o WHERE o.customer_id = d.customer_id)`,
      [settledForSeconds],
    );
    return erased;
  }

  async #eraseSettledOrders(settledForSeconds: number): Promise<number> {
    // Locked like for any other decision. An order somebody else is busy with is left for the next sweep.
    const settled = await this.client.query<{ id: OrderId }>(
      `SELECT o.id FROM orders o JOIN deleted_customers d ON d.customer_id = o.customer_id
        WHERE d.announced_at < NOW() - make_interval(secs => $2)
          AND o.status <> ALL($1)
          AND NOT EXISTS (
            SELECT 1 FROM saga_state s
             WHERE s.order_id = o.id AND s.updated_at > NOW() - make_interval(secs => $2))
        LIMIT $3
        FOR UPDATE OF o SKIP LOCKED`,
      [WAITING_STATUSES, settledForSeconds, ERASE_BATCH_SIZE],
    );
    if (!settled.rowCount) return 0;

    // Under the lock nobody can add an event any more. An order whose events are still to be sent waits for
    // them, so that no trace of it stays behind. The saga rows go with their orders (ON DELETE CASCADE).
    const erased = await this.client.query<{ id: OrderId }>(
      `DELETE FROM orders o
        WHERE o.id = ANY($1::uuid[])
          AND NOT EXISTS (
            SELECT 1 FROM outbox_messages m
             WHERE m.published_at IS NULL AND m.payload->>'orderId' = o.id::text)
        RETURNING o.id`,
      [settled.rows.map((row) => row.id)],
    );
    const orderIds = erased.rows.map((row) => row.id);
    if (orderIds.length === 0) return 0;
    await this.client.query(`DELETE FROM processed_messages WHERE order_id = ANY($1::uuid[])`, [orderIds]);
    await this.client.query(`DELETE FROM outbox_messages WHERE payload->>'orderId' = ANY($1::text[])`, [orderIds]);
    return orderIds.length;
  }

  /** Seconds until the saga is overdue in this state, on the database's clock; null for no deadline. */
  #timeoutOf(status: OrderStatus): number | null {
    return (this.timeouts as Partial<Record<OrderStatus, number>>)[status] || null;
  }

  async #enqueueEvents(order: Order): Promise<void> {
    for (const event of integrationEventsOf(order)) {
      await enqueueOutboxEvent(this.client, event);
    }
  }
}
