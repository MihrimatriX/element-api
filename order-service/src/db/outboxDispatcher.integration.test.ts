// The outbox relay on a real PostgreSQL. The broker is a function, so each test decides what it answers.
import "../testing/quiet.js";
import assert from "node:assert/strict";
import { after, before, beforeEach, describe, it } from "node:test";
import type { OutboxRow } from "../contracts/massTransit.js";
import { startTestDatabase } from "../testing/postgres.js";
import { enqueueOutboxEvent } from "./outbox.js";
import { dispatchOutboxBatch, drainOutbox } from "./outboxDispatcher.js";
import { createPool, inTransaction } from "./pool.js";
import { initDb } from "./schema.js";

const database = await startTestDatabase();

describe("outbox relay on PostgreSQL", { skip: !database && "needs Docker or DATABASE_URL" }, () => {
  if (!database) return;
  const pool = createPool(database.url);
  before(() => initDb(pool));
  after(async () => {
    await pool.end();
    await database.close();
  });
  beforeEach(() => pool.query("DELETE FROM outbox_messages"));

  /** Commits events 1…n in one transaction; `quantity` is their number. */
  const enqueue = (count: number) =>
    inTransaction(pool, async (client) => {
      for (let quantity = 1; quantity <= count; quantity++) {
        const payload = { orderId: "an-order", elementSymbol: "AU", quantity };
        await enqueueOutboxEvent(client, { type: "OrderCompletedEvent", payload });
      }
    });
  const numberOf = (row: OutboxRow) => (row.payload as { quantity: number }).quantity;
  const pending = async () =>
    (await pool.query("SELECT payload FROM outbox_messages WHERE published_at IS NULL ORDER BY created_at")).rows.map(numberOf);
  const acceptAll = async (rows: readonly OutboxRow[]) => rows.map((row) => row.id);

  it("publishes in the order the events were decided, a batch of 50 at a time, and each once", async () => {
    await enqueue(60);
    // Moves the first row behind the others on disk: only its timestamp still says that it is the oldest.
    await pool.query("UPDATE outbox_messages SET route = route WHERE payload->>'quantity' = '1'");
    const sent: number[] = [];
    const publish = async (rows: readonly OutboxRow[]) => (sent.push(...rows.map(numberOf)), acceptAll(rows));
    assert.equal(await dispatchOutboxBatch(pool, publish), 50);
    assert.equal(await dispatchOutboxBatch(pool, publish), 10);
    assert.equal(await dispatchOutboxBatch(pool, publish), 0);
    assert.deepEqual(sent, Array.from({ length: 60 }, (_, index) => index + 1));
  });

  it("keeps only what the broker refused, so one bad message does not hold up the others", async () => {
    await enqueue(3);
    const refuseSecond = async (rows: readonly OutboxRow[]) =>
      rows.filter((row) => numberOf(row) !== 2).map((row) => row.id);
    assert.equal(await dispatchOutboxBatch(pool, refuseSecond), 2);
    assert.deepEqual(await pending(), [2]);
  });

  it("sends a batch again under the same ids when it dies after the broker's confirm", async () => {
    await enqueue(2);
    const sent: string[][] = [];
    const crash = async (rows: readonly OutboxRow[]) => {
      sent.push(rows.map((row) => row.id));
      throw new Error("process died before the commit");
    };
    await assert.rejects(dispatchOutboxBatch(pool, crash), /process died/);
    assert.deepEqual(await pending(), [1, 2]);
    await dispatchOutboxBatch(pool, async (rows) => (sent.push(rows.map((row) => row.id)), acceptAll(rows)));
    assert.deepEqual(sent[1], sent[0]);
    assert.deepEqual(await pending(), []);
  });

  it("lets one instance relay at a time: a second finds nothing to do until the first is finished", async () => {
    await enqueue(1);
    let confirm!: () => void;
    const confirmed = new Promise<void>((resolve) => (confirm = resolve));
    let started!: () => void;
    const publishing = new Promise<void>((resolve) => (started = resolve));
    const first = dispatchOutboxBatch(pool, async (rows) => {
      started();
      await confirmed;
      return acceptAll(rows);
    });
    await publishing;
    const second = dispatchOutboxBatch(pool, async () => assert.fail("published by both instances"));
    await assert.doesNotReject(second).finally(confirm);
    assert.equal(await second, 0);
    assert.equal(await first, 1);
    assert.deepEqual(await pending(), []);
  });

  it("goes on to the next batch at once while batches are full, instead of 50 events per tick", async () => {
    await enqueue(120);
    await drainOutbox(pool, acceptAll);
    assert.deepEqual(await pending(), []);
  });

  it("does not publish an event whose transaction rolled back", async () => {
    await assert.rejects(
      inTransaction(pool, async (client) => {
        await enqueueOutboxEvent(client, { type: "OrderCompletedEvent", payload: { orderId: "x", elementSymbol: "AU", quantity: 1 } });
        throw new Error("rolled back");
      }),
    );
    assert.equal(await dispatchOutboxBatch(pool, acceptAll), 0);
  });
});
