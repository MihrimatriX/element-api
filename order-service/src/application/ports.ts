import type { Grams, Kredi } from "../domain/amounts.js";
import type { Decimal } from "../domain/decimal.js";
import type { CompoundSlug, CustomerId, ElementSymbol, OrderId } from "../domain/ids.js";
import type { Order } from "../domain/order.js";
import type { Compound } from "../domain/product.js";
import type { OrderStatus } from "../domain/sagaTransitions.js";

/** An element's live price per gram and the grams for sale. */
export interface Quote {
  readonly ask: Decimal;
  readonly last: Decimal;
  readonly available: Grams;
}

/**
 * Catalog, inventory and compound service. "no-price" and "unknown" are answers: asking again changes nothing.
 * "unavailable" is none: a service that had to be asked is away, too slow or failing.
 */
export interface Market {
  quote(symbol: ElementSymbol): Promise<Quote | "no-price" | "unavailable">;
  compound(slug: CompoundSlug): Promise<Compound | "unknown" | "unavailable">;
}

/** Wallet service. */
export interface Wallets {
  /** The customer's spendable KREDI, or null when the wallet cannot say. */
  balanceOf(customerId: CustomerId): Promise<Kredi | null>;
}

/** Identity of one broker message; a redelivery carries the same messageId. */
export interface Delivery {
  readonly messageId: string;
  readonly eventType: string;
}

/** A saga that stayed in `status` past its deadline. */
export interface OverdueSaga {
  readonly orderId: OrderId;
  readonly status: OrderStatus;
}

/** Everything one use case may write. All of it commits or rolls back together. */
export interface OrderUnitOfWork {
  /** Stores a newly placed order with its events; false (and nothing stored) when the id is taken. */
  add(order: Order): Promise<boolean>;
  /** Loads the order and keeps others from deciding about it until the unit of work ends. */
  lock(orderId: OrderId): Promise<Order | null>;
  /** Stores what a locked order decided: its new state, if it changed, and its events. */
  save(order: Order): Promise<void>;
  /** Records a consumed message; false when it was recorded before. */
  recordDelivery(delivery: Delivery, orderId: OrderId): Promise<boolean>;
  /** Whether the locked order is still in `status` and past its deadline. */
  isOverdue(saga: OverdueSaga): Promise<boolean>;
  /** Remembers that the account is gone, until eraseDeletedAccounts has nothing left to do for it. */
  noteDeletedAccount(customerId: CustomerId): Promise<void>;
  /**
   * For notes at least this old: deletes the account's orders, with every trace, that wait for nobody, last
   * changed at least as long ago and have no event left to publish; then the notes without orders.
   */
  eraseDeletedAccounts(settledForSeconds: number): Promise<number>;
}

/** Orders as the use cases that change them need them. */
export interface OrderStore {
  inTransaction<T>(work: (unit: OrderUnitOfWork) => Promise<T>): Promise<T>;
  find(orderId: OrderId): Promise<Order | null>;
  /** The customer's orders that still wait for another service, oldest first. */
  findWaiting(customerId: CustomerId): Promise<OrderId[]>;
  findOverdue(): Promise<OverdueSaga[]>;
  /** Gives every saga that has a deadline its full time again, from now on. Returns how many those were. */
  restartDeadlines(): Promise<number>;
}

/** Filters for one customer's order search; every filter is optional except the customer. */
export interface OrderSearch {
  readonly customerId: CustomerId;
  readonly status?: string;
  readonly elementSymbol?: string;
  /** Part of an order id or symbol. */
  readonly text?: string;
  readonly page: number;
  readonly pageSize: number;
}

/** One customer's orders in one status. */
export interface StatusTotal {
  readonly status: OrderStatus;
  readonly count: number;
  readonly totalPrice: Kredi;
}

/** Orders as the customer's pages read them; newest first. */
export interface OrderReader {
  find(orderId: OrderId): Promise<Order | null>;
  findRecent(customerId: CustomerId, limit: number): Promise<Order[]>;
  search(search: OrderSearch): Promise<{ total: number; orders: Order[] }>;
  totalsByStatus(customerId: CustomerId): Promise<StatusTotal[]>;
}
