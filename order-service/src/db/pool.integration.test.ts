// What the driver really reports when a database is away, and that a lost connection does not end the process:
// an "error" event without a listener would, and so end this test run.
import "../testing/quiet.js";
import assert from "node:assert/strict";
import { once } from "node:events";
import { createServer, type AddressInfo } from "node:net";
import { after, describe, it } from "node:test";
import type pg from "pg";
import { isDatabaseOutage } from "../databaseOutage.js";
import { startTestDatabase } from "../testing/postgres.js";
import { createPool, inTransaction } from "./pool.js";

describe("a database nobody can reach", () => {
  const outcomes = async (pool: pg.Pool, count: number) => {
    const settled = await Promise.allSettled(Array.from({ length: count }, () => pool.query("SELECT 1")));
    await pool.end();
    return settled.map((result) => (result.status === "rejected" ? isDatabaseOutage(result.reason) || result.reason : "answered"));
  };

  it("is an outage when it takes the connection and stays silent, also for those who wait for a free one", async () => {
    const silent = createServer((socket) => socket.on("error", () => {})).listen(0, "127.0.0.1");
    await once(silent, "listening");
    const url = `postgres://user:pass@127.0.0.1:${(silent.address() as AddressInfo).port}/orders`;
    // The pool holds 10 connections: two callers wait for one.
    assert.deepEqual(await outcomes(createPool(url, { connectTimeoutMs: 200 }), 12), Array(12).fill(true));
    silent.close();
  });

  it("is an outage when the port is closed or the name is gone", async () => {
    const closed = createServer().listen(0, "127.0.0.1");
    await once(closed, "listening");
    const { port } = closed.address() as AddressInfo;
    closed.close();
    await once(closed, "close");
    assert.deepEqual(await outcomes(createPool(`postgres://user:pass@127.0.0.1:${port}/orders`), 1), [true]);
    // Reserved never to exist (RFC 6761); without a network the lookup fails in another way or takes too long.
    assert.deepEqual(await outcomes(createPool("postgres://user:pass@no-such-host.invalid/orders", { connectTimeoutMs: 1000 }), 1), [true]);
  });
});

const database = await startTestDatabase();

describe("a connection PostgreSQL closes", { skip: !database && "needs Docker or DATABASE_URL" }, () => {
  if (!database) return;
  const pool = createPool(database.url);
  // Its own name keeps this one out of the terminations.
  const admin = createPool(database.url.replace(/application_name=\w+/, "application_name=order_test_admin"));
  after(async () => {
    await pool.end();
    await admin.end();
    await database.close();
  });
  const isUsable = async () => (await pool.query("SELECT 1 AS one")).rows[0].one === 1;
  const pidOf = async (client: pg.PoolClient) => (await client.query("SELECT pg_backend_pid() AS pid")).rows[0].pid;
  const terminate = (pid: number) => admin.query("SELECT pg_terminate_backend($1)", [pid]);
  // Not events.once: it listens for "error" too, and this is about nobody else doing so.
  const closing = (client: pg.PoolClient) => new Promise<void>((resolve) => client.once("end", resolve));

  it("is replaced when it was idle", async () => {
    const client = await pool.connect();
    const pid = await pidOf(client);
    client.release();
    await Promise.all([closing(client), terminate(pid)]);
    assert(await isUsable());
  });

  it("is an outage for the transaction that was on it, between two statements or in the middle of one", async () => {
    const betweenStatements = inTransaction(pool, async (client) => {
      const pid = await pidOf(client);
      await Promise.all([closing(client), terminate(pid)]);
      await client.query("SELECT 1");
    });
    await assert.rejects(betweenStatements, isDatabaseOutage);

    const duringStatement = inTransaction(pool, async (client) => {
      const pid = await pidOf(client);
      const sleeping = client.query("SELECT pg_sleep(30)");
      await Promise.all([sleeping, terminate(pid)]);
    });
    await assert.rejects(duringStatement, isDatabaseOutage);
    assert(await isUsable());
  });

  it("is given up when it stays silent, with the first error and without a second wait for the rollback", async () => {
    const impatient = createPool(database.url, { answerTimeoutMs: 300 });
    let pid = 0;
    const startedAt = Date.now();
    const unanswered = inTransaction(impatient, async (client) => {
      pid = await pidOf(client);
      await client.query("SELECT pg_sleep(30)");
    });
    await assert.rejects(unanswered, isDatabaseOutage);
    await assert.rejects(impatient.query("SELECT pg_sleep(30)"), isDatabaseOutage);
    assert(Date.now() - startedAt < 850, "each silence is waited for once");
    assert.equal(impatient.totalCount, 0, "a connection that owes an answer is not used again");
    assert.notEqual((await impatient.query("SELECT pg_backend_pid() AS pid")).rows[0].pid, pid);
    await impatient.end();
  });

  it("is waited for as long as it takes where the work grows with the data", async () => {
    const patient = createPool(database.url, { answerTimeoutMs: 0 });
    await patient.query("SELECT pg_sleep(0.5)");
    await patient.end();
  });
});
