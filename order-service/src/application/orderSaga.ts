import { inTransaction } from "../db/pool.js";
import {
  findUnfinishedOrderIds,
  isSagaStillExpired,
  lockOrder,
  saveOrder,
} from "../db/orders.js";
import { tryMarkMessageProcessed } from "../db/outbox.js";
import type { CancelOutcome, SagaEventDetails } from "../domain/order.js";

/** A saga event from the broker after parsing: its type, de-duplication id, order and optional details. */
export interface SagaEvent extends SagaEventDetails {
  type: string;
  messageId: string;
  orderId: string;
}

/**
 * Use case: apply one saga event to its order, as one transaction. Locks the order, records the message id
 * (a redelivery stops here), lets the Order decide, then stores its new state and outgoing events.
 * An event for an unknown order is ignored. Wallet owns the actual debit and holdings; the order only requests them.
 */
export async function applySagaEvent(event: SagaEvent): Promise<void> {
  await inTransaction(async (client) => {
    const order = await lockOrder(client, event.orderId);
    if (!order) return;
    const isFirstDelivery = await tryMarkMessageProcessed(
      client,
      event.messageId,
      event.type,
      order.facts.id,
    );
    if (!isFirstDelivery) return;

    order.apply(event.type, event);
    await saveOrder(client, order);
  });
}

/**
 * Use case: fail a saga that stayed in `state` past its deadline, as one transaction. Locks the order and
 * re-checks the deadline first, so a saga event that moved the order on in the meantime wins.
 * Returns whether the order was failed.
 */
export async function expireSaga(
  orderId: string,
  state: string,
): Promise<boolean> {
  return inTransaction(async (client) => {
    const order = await lockOrder(client, orderId);
    const isExpired =
      order && (await isSagaStillExpired(client, orderId, state));
    if (!order || !isExpired || !order.expire()) return false;
    await saveOrder(client, order);
    return true;
  });
}

/**
 * Use case: the customer cancels one of their orders, as one transaction. The order is locked first, so the
 * cancellation and a saga event for the same order never decide at once: whichever takes the lock first
 * wins, and the other sees the result. "not-found" also covers an order that belongs to somebody else.
 */
export async function cancelOrder(
  orderId: string,
  customerId: string,
): Promise<CancelOutcome | "not-found"> {
  return inTransaction(async (client) => {
    const order = await lockOrder(client, orderId);
    if (!order || order.facts.customerId !== customerId) return "not-found";
    const outcome = order.cancel("customer");
    await saveOrder(client, order);
    return outcome;
  });
}

/**
 * Use case: stop every unfinished order of a deleted account, each in its own transaction. Without this
 * such an order would run to the end and ask the wallet to credit grams to a customer it no longer knows.
 * Returns how many orders were cancelled; a repeat of the announcement finds none.
 */
export async function cancelOrdersOfDeletedAccount(
  customerId: string,
): Promise<number> {
  let cancelled = 0;
  for (const orderId of await findUnfinishedOrderIds(customerId)) {
    const wasCancelled = await inTransaction(async (client) => {
      const order = await lockOrder(client, orderId);
      // A saga event may have finished the order since the list was read.
      if (!order || order.cancel("account-deleted") !== "cancelled") return false;
      await saveOrder(client, order);
      return true;
    });
    if (wasCancelled) cancelled++;
  }
  return cancelled;
}
