import type pg from "pg";
import type { OutboxRow } from "../contracts/massTransit.js";
import { fetchPendingOutbox, markOutboxPublished, takeRelayLease } from "./outbox.js";
import { inTransaction } from "./pool.js";

/** Most outbox rows published per batch; a full batch means more rows are waiting. */
const OUTBOX_BATCH_SIZE = 50;

/** Broker side of the relay: sends the rows in order and returns the ids the broker accepted. */
export type PublishRows = (rows: readonly OutboxRow[]) => Promise<string[]>;

/**
 * Publishes one batch of pending rows, oldest first, and marks what RabbitMQ accepted. Returns how many that
 * was. The transaction holds the relay lease, not business data: if the process dies after the broker's
 * confirm and before the commit, the rows are still pending and go out again under the same message id, by
 * which consumers recognise them. Delivery is at least once, never lost.
 */
export async function dispatchOutboxBatch(pool: pg.Pool, publish: PublishRows): Promise<number> {
  return inTransaction(pool, async (client) => {
    if (!(await takeRelayLease(client))) return 0;
    const rows = await fetchPendingOutbox(client, OUTBOX_BATCH_SIZE);
    if (rows.length === 0) return 0;
    const acceptedIds = await publish(rows);
    await markOutboxPublished(client, acceptedIds);
    return acceptedIds.length;
  });
}

/**
 * Publishes batches until one is not full. A full batch means more is waiting, and idling a whole poll interval
 * then capped the platform at ~100 messages/s ≈ 11 orders/s.
 */
export async function drainOutbox(pool: pg.Pool, publish: PublishRows): Promise<void> {
  while ((await dispatchOutboxBatch(pool, publish)) === OUTBOX_BATCH_SIZE);
}
