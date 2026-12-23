import "./testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { setImmediate as macrotask, setTimeout as delay } from "node:timers/promises";
import { DatabaseOutages, isDatabaseOutage } from "./databaseOutage.js";
import { logger } from "./observability.js";

const withCode = (code: string) => Object.assign(new Error(code), { code });
const away = () => withCode("ECONNREFUSED");
const running = new AbortController().signal;

describe("isDatabaseOutage", () => {
  it("knows a database that is stopping, starting, full, unreachable or without a name", () => {
    for (const code of [
      "57P01", "57P02", "57P03", "53300", "08006", "08001",
      "ECONNREFUSED", "ECONNRESET", "ETIMEDOUT", "EPIPE", "EHOSTUNREACH", "ENETUNREACH", "EAI_AGAIN", "ENOTFOUND",
    ]) {
      assert.equal(isDatabaseOutage(withCode(code)), true, code);
    }
  });

  it("knows a database that has fallen silent", () => {
    assert.equal(isDatabaseOutage(new Error("Query read timeout")), true);
  });

  it("finds the outage behind another error", () => {
    assert.equal(isDatabaseOutage(new Error("could not store", { cause: away() })), true);
  });

  it("does not take an error for an outage that waiting cannot fix", () => {
    for (const code of ["28P01", "3D000", "42P07", "42601", "23505", "40P01"]) {
      assert.equal(isDatabaseOutage(withCode(code)), false, code);
    }
    for (const other of [new Error("no code"), "not an error", null, undefined]) {
      assert.equal(isDatabaseOutage(other), false);
    }
  });
});

describe("DatabaseOutages", () => {
  it("runs the work again when the database is back, however long that takes", async () => {
    let probes = 0;
    let runs = 0;
    const outages = new DatabaseOutages(async () => {
      if (++probes < 200) throw away();
    }, running, 0);
    const result = await outages.outlast(async () => {
      if (++runs === 1) throw away();
      return "done";
    });
    assert.deepEqual([result, runs, probes], ["done", 2, 200]);
  });

  it("asks the database once for everything that waits, and not at all while it works", async () => {
    let probes = 0;
    const outages = new DatabaseOutages(async () => {
      probes++;
    }, running, 0);
    await outages.outlast(async () => {});
    assert.equal(probes, 0);
    const failingOnce = () => {
      let runs = 0;
      return outages.outlast(async () => {
        if (++runs === 1) throw away();
      });
    };
    await Promise.all(Array.from({ length: 16 }, failingOnce));
    assert.equal(probes, 1);
  });

  it("waits in every outage, not only in the first", async () => {
    let probes = 0;
    const outages = new DatabaseOutages(async () => {
      probes++;
    }, running, 0);
    let runs = 0;
    await outages.outlast(async () => {
      if (++runs < 3) throw away();
    });
    assert.deepEqual([runs, probes], [3, 2]);
  });

  it("leaves every other error to the caller, also one that shows up after an outage", async () => {
    const outages = new DatabaseOutages(async () => {}, running, 0);
    let runs = 0;
    const work = async () => {
      throw ++runs === 1 ? away() : withCode("28P01");
    };
    await assert.rejects(outages.outlast(work), /28P01/);
    await assert.rejects(outages.outlast(work), /28P01/);
    assert.equal(runs, 3);
  });

  it("is over as soon as the database answers anything, so a wrong password is not waited for", async () => {
    const outages = new DatabaseOutages(async () => {
      throw withCode("28P01");
    }, running, 0);
    let runs = 0;
    await outages.outlast(async () => {
      if (++runs === 1) throw away();
    });
    assert.equal(runs, 2);
  });

  it("gives a wait up when the service stops, with the error it waited for", async () => {
    const stopping = new AbortController();
    const outages = new DatabaseOutages(async () => {}, stopping.signal, 60_000);
    const waiting = assert.rejects(
      outages.outlast(async () => {
        throw away();
      }),
      /ECONNREFUSED/,
    );
    await macrotask();
    stopping.abort();
    assert.equal(await Promise.race([waiting.then(() => "over"), delay(5000, "still waiting", { ref: false })]), "over");
  });

  it("says once that the database is away and once that it is back", async (t) => {
    const lines: string[] = [];
    for (const level of ["error", "warn", "info"] as const) {
      t.mock.method(logger, level, (_details: object, text: string) => lines.push(`${level}: ${text}`));
    }
    let probes = 0;
    const outages = new DatabaseOutages(async () => {
      if (++probes < 50) throw away();
    }, running, 0);
    let runs = 0;
    await outages.outlast(async () => {
      if (++runs === 1) throw away();
    });
    assert.deepEqual(lines, ["error: PostgreSQL is away; waiting for it", "info: PostgreSQL is back"]);
  });
});
