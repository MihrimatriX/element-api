import type pg from "pg";
import { Grams, Kredi } from "../domain/amounts.js";
import type { CustomerId, ElementSymbol, OrderId } from "../domain/ids.js";
import { Order } from "../domain/order.js";
import type { OrderStatus } from "../domain/sagaTransitions.js";

/** One row of the `orders` table as returned by `SELECT *` (NUMERIC columns arrive as exact text). */
export interface OrderRow {
  id: string;
  customer_id: string;
  element_symbol: string;
  quantity: string;
  total_price: string;
  status: string;
  tracking_number: string | null;
  compound_slug: string | null;
  compound_formula: string | null;
  product_label: string | null;
  created_at: Date;
}

/** Loads one order without locking it, or null when it does not exist. */
export async function findOrder(pool: pg.Pool, orderId: OrderId): Promise<Order | null> {
  const result = await pool.query<OrderRow>(`SELECT * FROM orders WHERE id = $1`, [orderId]);
  return result.rows[0] ? orderFromRow(result.rows[0]) : null;
}

/** Rebuilds the Order from its row. What was stored was valid then, so nothing is checked again. */
export function orderFromRow(row: OrderRow): Order {
  return Order.restore(
    {
      id: row.id as OrderId,
      customerId: row.customer_id as CustomerId,
      elementSymbol: row.element_symbol as ElementSymbol,
      quantity: Grams.of(row.quantity),
      totalPrice: Kredi.of(row.total_price),
      compoundSlug: row.compound_slug,
      compoundFormula: row.compound_formula,
      productLabel: row.product_label,
      placedAt: row.created_at,
    },
    row.status as OrderStatus,
    row.tracking_number,
  );
}
