import { Kredi } from "../domain/amounts.js";
import type { CustomerId, OrderId } from "../domain/ids.js";
import type { Order } from "../domain/order.js";
import type { OrderReader, OrderSearch } from "./ports.js";

/** Orders in the plain list; older ones are reached by searching page by page. */
const RECENT_ORDERS = 100;

/** One customer's order counts and what they spent. */
export interface OrderStats {
  readonly total: number;
  readonly totalSpent: Kredi;
  readonly byStatus: Readonly<Record<string, number>>;
}

/** What customers read about their own orders. No transaction: each answer is one or two plain reads. */
export class OrderQueries {
  constructor(private readonly orders: OrderReader) {}

  /** One of the customer's orders; somebody else's order is reported like one that does not exist. */
  async find(orderId: OrderId, customerId: CustomerId): Promise<Order | null> {
    const order = await this.orders.find(orderId);
    return order?.facts.customerId === customerId ? order : null;
  }

  recent(customerId: CustomerId): Promise<Order[]> {
    return this.orders.findRecent(customerId, RECENT_ORDERS);
  }

  search(search: OrderSearch): Promise<{ total: number; orders: Order[] }> {
    return this.orders.search(search);
  }

  async stats(customerId: CustomerId): Promise<OrderStats> {
    const byStatus: Record<string, number> = {};
    let total = 0;
    let totalSpent = Kredi.ZERO;
    for (const { status, count, totalPrice } of await this.orders.totalsByStatus(customerId)) {
      byStatus[status] = count;
      total += count;
      // A failed order was never charged or has been refunded: it is not money spent.
      if (status !== "Failed") totalSpent = totalSpent.plus(totalPrice);
    }
    return { total, totalSpent, byStatus };
  }
}
