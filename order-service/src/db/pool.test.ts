import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type pg from "pg";
import { inTransaction } from "./pool.js";

/** A pool whose one client records its statements and fails the ones named in `failing`. */
function fakePool(failing: Record<string, string> = {}) {
  const log: string[] = [];
  const client = {
    query: async (sql: string) => {
      log.push(sql);
      if (failing[sql]) throw new Error(failing[sql]);
    },
    release: (discard: boolean) => log.push(discard ? "discarded" : "returned"),
  };
  return { log, pool: { connect: async () => client } as unknown as pg.Pool };
}

describe("inTransaction", () => {
  const failingWork = async () => {
    throw new Error("the real cause");
  };

  it("commits what the work returns", async () => {
    const { log, pool } = fakePool();
    assert.equal(await inTransaction(pool, async () => 42), 42);
    assert.deepEqual(log, ["BEGIN", "COMMIT", "returned"]);
  });

  it("rolls back and passes the error on", async () => {
    const { log, pool } = fakePool();
    await assert.rejects(inTransaction(pool, failingWork), /the real cause/);
    assert.deepEqual(log, ["BEGIN", "ROLLBACK", "returned"]);
  });

  it("reports the first error, not the failed rollback, and discards the broken connection", async () => {
    const { log, pool } = fakePool({ ROLLBACK: "connection gone" });
    await assert.rejects(inTransaction(pool, failingWork), /the real cause/);
    assert.deepEqual(log, ["BEGIN", "ROLLBACK", "discarded"]);
  });

  it("does not ask a connection that has fallen silent for a rollback", async () => {
    const { log, pool } = fakePool({ COMMIT: "Query read timeout" });
    await assert.rejects(inTransaction(pool, async () => 42), /Query read timeout/);
    assert.deepEqual(log, ["BEGIN", "COMMIT", "discarded"]);
  });

  it("does not report success when the commit fails", async () => {
    const { pool } = fakePool({ COMMIT: "could not commit" });
    await assert.rejects(inTransaction(pool, async () => 42), /could not commit/);
  });
});
