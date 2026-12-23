import type {
  Delivery,
  OrderReader,
  OrderSearch,
  OrderStore,
  OrderUnitOfWork,
  OverdueSaga,
  StatusTotal,
} from "../application/ports.js";
import { Kredi } from "../domain/amounts.js";
import type { CustomerId, OrderId } from "../domain/ids.js";
import { Order, type OrderEvent, type OrderFacts } from "../domain/order.js";
import { sagaCanTimeOut, type OrderStatus } from "../domain/sagaTransitions.js";

interface StoredOrder {
  readonly facts: OrderFacts;
  readonly status: OrderStatus;
  readonly trackingNumber: string | null;
}

/**
 * Orders in memory, for use-case tests that need no database: what a use case decides, not how it is stored.
 * Locks and rollback are PostgreSQL's job and are tested there. An order saved here counts as recently
 * changed, so eraseDeletedAccounts leaves it alone.
 */
export class InMemoryOrders implements OrderStore, OrderReader, OrderUnitOfWork {
  readonly overdue = new Set<OrderId>();
  readonly #orders = new Map<OrderId, StoredOrder>();
  readonly #events = new Map<OrderId, OrderEvent["type"][]>();
  readonly #deliveries = new Set<string>();
  readonly #recentlyChanged = new Set<OrderId>();
  readonly #deletedAccounts = new Set<CustomerId>();

  /** Puts an order into any state, without events. */
  given(facts: OrderFacts, status: OrderStatus): void {
    this.#orders.set(facts.id, { facts, status, trackingNumber: null });
  }

  statusOf(orderId: OrderId): OrderStatus | undefined {
    return this.#orders.get(orderId)?.status;
  }

  /** Types of the events stored for an order, oldest first. */
  eventsOf(orderId: OrderId): OrderEvent["type"][] {
    return this.#events.get(orderId) ?? [];
  }

  inTransaction<T>(work: (unit: OrderUnitOfWork) => Promise<T>): Promise<T> {
    return work(this);
  }

  async find(orderId: OrderId): Promise<Order | null> {
    const stored = this.#orders.get(orderId);
    return stored ? Order.restore(stored.facts, stored.status, stored.trackingNumber) : null;
  }

  lock(orderId: OrderId): Promise<Order | null> {
    return this.find(orderId);
  }

  async add(order: Order): Promise<boolean> {
    if (this.#orders.has(order.facts.id)) return false;
    await this.save(order);
    return true;
  }

  async save(order: Order): Promise<void> {
    const { facts, status, trackingNumber } = order;
    this.#orders.set(facts.id, { facts, status, trackingNumber });
    this.#events.set(facts.id, [...this.eventsOf(facts.id), ...order.events.map((event) => event.type)]);
    this.#recentlyChanged.add(facts.id);
  }

  async recordDelivery(delivery: Delivery): Promise<boolean> {
    const isNew = !this.#deliveries.has(delivery.messageId);
    this.#deliveries.add(delivery.messageId);
    return isNew;
  }

  async isOverdue(saga: OverdueSaga): Promise<boolean> {
    return this.overdue.has(saga.orderId) && this.statusOf(saga.orderId) === saga.status;
  }

  async findOverdue(): Promise<OverdueSaga[]> {
    return [...this.overdue].map((orderId) => ({ orderId, status: this.statusOf(orderId)! }));
  }

  async restartDeadlines(): Promise<number> {
    const restarted = this.overdue.size;
    this.overdue.clear();
    return restarted;
  }

  async findWaiting(customerId: CustomerId): Promise<OrderId[]> {
    return this.#of(customerId).filter((order) => sagaCanTimeOut(order.status)).map((order) => order.facts.id);
  }

  async noteDeletedAccount(customerId: CustomerId): Promise<void> {
    this.#deletedAccounts.add(customerId);
  }

  async eraseDeletedAccounts(): Promise<number> {
    const settled = [...this.#deletedAccounts]
      .flatMap((customerId) => this.#of(customerId))
      .filter(({ facts, status }) => !sagaCanTimeOut(status) && !this.#recentlyChanged.has(facts.id));
    for (const { facts } of settled) this.#orders.delete(facts.id);
    return settled.length;
  }

  async findRecent(customerId: CustomerId, limit: number): Promise<Order[]> {
    return this.#newestFirst(customerId).slice(0, limit);
  }

  async search({ customerId, page, pageSize }: OrderSearch): Promise<{ total: number; orders: Order[] }> {
    const orders = this.#newestFirst(customerId);
    return { total: orders.length, orders: orders.slice((page - 1) * pageSize, page * pageSize) };
  }

  async totalsByStatus(customerId: CustomerId): Promise<StatusTotal[]> {
    const totals = new Map<OrderStatus, StatusTotal>();
    for (const { status, facts } of this.#of(customerId)) {
      const { count, totalPrice } = totals.get(status) ?? { count: 0, totalPrice: Kredi.ZERO };
      totals.set(status, { status, count: count + 1, totalPrice: totalPrice.plus(facts.totalPrice) });
    }
    return [...totals.values()];
  }

  #of(customerId: CustomerId): StoredOrder[] {
    return [...this.#orders.values()].filter((order) => order.facts.customerId === customerId);
  }

  #newestFirst(customerId: CustomerId): Order[] {
    return this.#of(customerId)
      .sort((a, b) => b.facts.placedAt.getTime() - a.facts.placedAt.getTime())
      .map((order) => Order.restore(order.facts, order.status, order.trackingNumber));
  }
}
