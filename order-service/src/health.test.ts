import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { runHealthChecks } from "./health.js";

describe("runHealthChecks", () => {
  it("is healthy only when every probe is, and names the one that is not", async () => {
    const up = async () => {};
    const outcome = async (probes: Parameters<typeof runHealthChecks>[0]) => {
      const { status, checks } = await runHealthChecks(probes);
      return [status, checks.map(({ name, ok }) => [name, ok])];
    };
    assert.deepEqual(await outcome({ PostgreSQL: up, RabbitMQ: up }), [
      "Healthy",
      [["PostgreSQL", true], ["RabbitMQ", true]],
    ]);
    const throwing = () => {
      throw new Error("channel not ready");
    };
    const rejecting = async () => {
      throw new Error("connection refused");
    };
    assert.deepEqual(await outcome({ PostgreSQL: rejecting, RabbitMQ: throwing, Other: up }), [
      "Unhealthy",
      [["PostgreSQL", false], ["RabbitMQ", false], ["Other", true]],
    ]);
  });
});
