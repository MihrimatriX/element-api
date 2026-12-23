import { randomUUID } from "node:crypto";
import type pg from "pg";
import type { IntegrationEvent } from "../contracts/integrationEvents.js";
import { exchangeName, type OutboxRow } from "../contracts/massTransit.js";

/** Any fixed number: the name of the relay lease among this database's advisory locks. */
const RELAY_LEASE = 5003;

/**
 * Stores an integration event in the outbox inside the caller's transaction.
 * The dispatcher publishes it to the event's fanout exchange later, so the event goes out only if the transaction commits.
 */
export async function enqueueOutboxEvent(client: pg.PoolClient, event: IntegrationEvent): Promise<void> {
  // clock_timestamp(), not the column default NOW(): NOW() is the transaction start, so every row of one
  // transaction would tie on created_at and the relay could publish e.g. Failed before StockReserved.
  await client.query(
    `INSERT INTO outbox_messages (id, message_type, payload, route, route_target, created_at)
     VALUES ($1, $2, $3, 'exchange', $4, clock_timestamp())`,
    [randomUUID(), event.type, JSON.stringify(event.payload), exchangeName(event.type)],
  );
}

/**
 * Takes the relay lease until the transaction ends; false while another instance holds it. One relay at a
 * time, because two would publish the same rows twice, and rows split between two (SKIP LOCKED) could
 * overtake each other: a customer would hear "Shipping" before "StockReserved".
 */
export async function takeRelayLease(client: pg.PoolClient): Promise<boolean> {
  const result = await client.query<{ taken: boolean }>(
    "SELECT pg_try_advisory_xact_lock($1) AS taken",
    [RELAY_LEASE],
  );
  return result.rows[0].taken;
}

/** Returns up to `limit` unpublished outbox rows, oldest first. */
export async function fetchPendingOutbox(client: pg.PoolClient, limit: number): Promise<OutboxRow[]> {
  const result = await client.query<OutboxRow>(
    `SELECT id, message_type, payload, route, route_target
     FROM outbox_messages
     WHERE published_at IS NULL
     ORDER BY created_at
     LIMIT $1`,
    [limit],
  );
  return result.rows;
}

/** Marks the rows RabbitMQ confirmed as published (one UPDATE per batch). */
export async function markOutboxPublished(client: pg.PoolClient, ids: string[]): Promise<void> {
  await client.query(
    `UPDATE outbox_messages SET published_at = NOW() WHERE id = ANY($1::uuid[])`,
    [ids],
  );
}
