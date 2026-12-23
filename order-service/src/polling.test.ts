import "./testing/quiet.js";
import assert from "node:assert/strict";
import { beforeEach, describe, it } from "node:test";
import { startPolling } from "./polling.js";

const macrotask = () => new Promise((resolve) => setImmediate(resolve));

describe("startPolling", () => {
  let runs = 0;
  let finish: () => void = () => {};
  /** A job that works until `finish` is called. */
  const slowJob = () => {
    runs++;
    return new Promise<void>((resolve) => (finish = resolve));
  };
  beforeEach(() => {
    runs = 0;
  });

  it("skips a tick while the previous run still works", async (t) => {
    t.mock.timers.enable({ apis: ["setInterval"] });
    startPolling("job", 100, slowJob);
    t.mock.timers.tick(300);
    assert.equal(runs, 1);
    finish();
    await macrotask();
    t.mock.timers.tick(100);
    assert.equal(runs, 2);
  });

  it("goes on after a failed run", async (t) => {
    t.mock.timers.enable({ apis: ["setInterval"] });
    startPolling("job", 100, async () => {
      runs++;
      throw new Error("database down");
    });
    t.mock.timers.tick(100);
    await macrotask();
    t.mock.timers.tick(100);
    assert.equal(runs, 2);
  });

  it("stops by starting nothing new and waiting for the run that is on", async (t) => {
    t.mock.timers.enable({ apis: ["setInterval"] });
    const poller = startPolling("job", 100, slowJob);
    t.mock.timers.tick(100);
    let isStopped = false;
    const stopping = poller.stop().then(() => (isStopped = true));
    await macrotask();
    assert.equal(isStopped, false, "the run still works");
    finish();
    await stopping;
    t.mock.timers.tick(300);
    assert.equal(runs, 1);
  });

  it("stops at once when nothing runs", async (t) => {
    t.mock.timers.enable({ apis: ["setInterval"] });
    await startPolling("job", 100, slowJob).stop();
    t.mock.timers.tick(300);
    assert.equal(runs, 0);
  });
});
