import type { Kredi } from "../domain/amounts.js";
import type { CustomerId, OrderId } from "../domain/ids.js";
import type { CancelOutcome, Order } from "../domain/order.js";
import type { SagaEvent } from "../domain/sagaTransitions.js";
import type { Delivery, OrderStore, OverdueSaga } from "./ports.js";

/**
 * Seconds a deleted account's order is kept after it ended and after the deletion was heard of. A saga reply
 * can still arrive for a Failed order, and it needs the order to release its stock or refund its payment.
 * The second half counts after an outage: such a reply may then wait in the queue behind the announcement.
 */
const ERASE_SETTLED_AFTER_SECONDS = 600;

/** What a customer's cancellation came to; the order is as it is now. */
export type CancelResult =
  | { readonly outcome: "not-found" }
  | { readonly outcome: CancelOutcome; readonly order: Order };

/**
 * The use cases that move a placed order. Each is one transaction in the same order: lock the order, let it
 * decide, store the decision and its events. Two of them can therefore never decide about one order at the
 * same time; whichever locks first wins, and the other sees the result.
 */
export class OrderSaga {
  constructor(
    private readonly orders: OrderStore,
    private readonly creditLimit: Kredi,
  ) {}

  /**
   * Applies what another service answered. The message id is recorded in the same transaction, so a
   * redelivery does nothing and a rolled-back attempt can be repeated. An unknown order is ignored:
   * it belonged to an account that has been erased since.
   */
  async applyEvent(orderId: OrderId, event: SagaEvent, delivery: Delivery): Promise<void> {
    await this.orders.inTransaction(async (unit) => {
      const order = await unit.lock(orderId);
      if (!order || !(await unit.recordDelivery(delivery, orderId))) return;
      order.apply(event, this.creditLimit);
      await unit.save(order);
    });
  }

  /** The customer gives an order up. "not-found" also covers an order that belongs to somebody else. */
  async cancel(orderId: OrderId, customerId: CustomerId): Promise<CancelResult> {
    return this.orders.inTransaction(async (unit) => {
      const order = await unit.lock(orderId);
      if (order?.facts.customerId !== customerId) return { outcome: "not-found" };
      const outcome = order.cancel("customer");
      await unit.save(order);
      return { outcome, order };
    });
  }

  findOverdue(): Promise<OverdueSaga[]> {
    return this.orders.findOverdue();
  }

  /** For the time after a gap in which no answer could arrive: nothing counts as overdue until it has waited anew. */
  restartDeadlines(): Promise<number> {
    return this.orders.restartDeadlines();
  }

  /**
   * Fails an order whose saga is overdue. The deadline is checked again under the lock: an answer that
   * arrived in the meantime, or another instance that swept first, wins. Returns whether it was failed.
   */
  async expire(saga: OverdueSaga): Promise<boolean> {
    return this.orders.inTransaction(async (unit) => {
      const order = await unit.lock(saga.orderId);
      if (!order || !(await unit.isOverdue(saga)) || !order.expire()) return false;
      await unit.save(order);
      return true;
    });
  }

  /**
   * An account was deleted: notes it, then stops its unfinished orders, each in its own transaction. Without
   * that such an order would run to the end and credit grams to a customer the wallet no longer knows.
   * Returns how many were stopped. Erasing is the note's job (eraseDeletedAccounts), so it does not matter
   * how often, how late or how close together the deletion is announced.
   */
  async closeAccount(customerId: CustomerId): Promise<number> {
    await this.orders.inTransaction((unit) => unit.noteDeletedAccount(customerId));
    let stopped = 0;
    for (const orderId of await this.orders.findWaiting(customerId)) {
      if (await this.#stop(orderId)) stopped++;
    }
    return stopped;
  }

  /**
   * Erases the orders of every noted account, whatever way they ended, once they are settled, and the note
   * when nothing is left. Runs in the background until that is so. Returns how many orders it erased.
   */
  eraseDeletedAccounts(): Promise<number> {
    return this.orders.inTransaction((unit) => unit.eraseDeletedAccounts(ERASE_SETTLED_AFTER_SECONDS));
  }

  #stop(orderId: OrderId): Promise<boolean> {
    return this.orders.inTransaction(async (unit) => {
      const order = await unit.lock(orderId);
      // A saga event may have finished the order since the list was read.
      if (order?.cancel("account-deleted") !== "cancelled") return false;
      await unit.save(order);
      return true;
    });
  }
}
