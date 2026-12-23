import type pg from "pg";
import type { OrderReader, OrderSearch, StatusTotal } from "../application/ports.js";
import { Kredi } from "../domain/amounts.js";
import type { CustomerId, OrderId } from "../domain/ids.js";
import type { Order } from "../domain/order.js";
import type { OrderStatus } from "../domain/sagaTransitions.js";
import { findOrder, orderFromRow, type OrderRow } from "./orderRow.js";

/** Newest first; the id settles orders of the same instant, so a page never repeats or skips one. */
const NEWEST_FIRST = "ORDER BY created_at DESC, id";

/** The customer's reads, straight from the orders table. */
export class PgOrderReader implements OrderReader {
  constructor(private readonly pool: pg.Pool) {}

  find(orderId: OrderId): Promise<Order | null> {
    return findOrder(this.pool, orderId);
  }

  async findRecent(customerId: CustomerId, limit: number): Promise<Order[]> {
    const result = await this.pool.query<OrderRow>(
      `SELECT * FROM orders WHERE customer_id = $1 ${NEWEST_FIRST} LIMIT $2`,
      [customerId, limit],
    );
    return result.rows.map(orderFromRow);
  }

  /** Values are always bound as SQL parameters, never concatenated into the query text. */
  async search(search: OrderSearch): Promise<{ total: number; orders: Order[] }> {
    const values: unknown[] = [];
    const addValue = (value: unknown): string => `$${values.push(value)}`;

    const conditions = [`customer_id = ${addValue(search.customerId)}`];
    if (search.status) {
      conditions.push(`status = ${addValue(search.status)}`);
    }
    if (search.elementSymbol) {
      conditions.push(`element_symbol = ${addValue(search.elementSymbol.toUpperCase())}`);
    }
    const text = search.text?.trim();
    if (text) {
      const pattern = addValue(`%${text}%`);
      conditions.push(`(id::text ILIKE ${pattern} OR element_symbol ILIKE ${pattern})`);
    }
    const where = conditions.join(" AND ");

    const count = await this.pool.query<{ total: number }>(
      `SELECT COUNT(*)::int AS total FROM orders WHERE ${where}`,
      values,
    );
    const limit = addValue(search.pageSize);
    const offset = addValue((search.page - 1) * search.pageSize);
    const page = await this.pool.query<OrderRow>(
      `SELECT * FROM orders WHERE ${where} ${NEWEST_FIRST} LIMIT ${limit} OFFSET ${offset}`,
      values,
    );
    return { total: count.rows[0].total, orders: page.rows.map(orderFromRow) };
  }

  async totalsByStatus(customerId: CustomerId): Promise<StatusTotal[]> {
    const result = await this.pool.query<{ status: OrderStatus; count: number; total: string }>(
      `SELECT status, COUNT(*)::int AS count, SUM(total_price) AS total
         FROM orders WHERE customer_id = $1 GROUP BY status`,
      [customerId],
    );
    return result.rows.map(({ status, count, total }) => ({ status, count, totalPrice: Kredi.of(total) }));
  }
}
