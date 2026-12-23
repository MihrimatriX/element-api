// What the API refuses before any use case runs. The use cases here are proxies that fail when touched.
import "./testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { createApp, type AppDependencies } from "./app.js";
import type { HealthReport } from "./health.js";
import { keysMatch } from "./httpAuth.js";
import { withServer } from "./testing/server.js";

const INTERNAL_API_KEY = "app-test-key";
const CUSTOMER = "550e8400-e29b-41d4-a716-446655440000";
const ORDERS = "/api/v1/orders";

const untouchable = <T extends object>(name: string) =>
  new Proxy({} as T, {
    get: (_target, member) => assert.fail(`${name}.${String(member)} was reached`),
  });

const appWith = (health: HealthReport["status"] = "Healthy") =>
  createApp({
    placeOrder: untouchable<AppDependencies["placeOrder"]>("placeOrder"),
    orderSaga: untouchable<AppDependencies["orderSaga"]>("orderSaga"),
    orderQueries: untouchable<AppDependencies["orderQueries"]>("orderQueries"),
    internalApiKey: INTERNAL_API_KEY,
    checkHealth: async () => ({ status: health, checks: [{ name: "PostgreSQL", ok: health === "Healthy", ms: 1 }] }),
  });

const signedIn = { INTERNAL_API_KEY, "X-User-Id": CUSTOMER, "Content-Type": "application/json" };

async function refusal(base: string, path: string, init: RequestInit = {}) {
  const response = await fetch(base + path, init);
  assert.match(response.headers.get("content-type") ?? "", /^application\/problem\+json/);
  const { status, detail } = (await response.json()) as { status: number; detail: string };
  assert.equal(status, response.status);
  return [status, detail];
}

describe("the order endpoints", () => {
  it("answer 401 without the gateway's key and without a customer, on every route", () =>
    withServer(appWith(), async (base) => {
      const routes = [
        ["GET", ORDERS],
        ["POST", ORDERS],
        ["GET", `${ORDERS}/search`],
        ["GET", `${ORDERS}/stats`],
        ["GET", `${ORDERS}/${CUSTOMER}`],
        ["POST", `${ORDERS}/${CUSTOMER}/cancel`],
      ];
      for (const [method, path] of routes) {
        const withHeaders = (headers: Record<string, string>) => refusal(base, path, { method, headers });
        assert.deepEqual(await withHeaders({ "X-User-Id": CUSTOMER }), [401, "Unauthorized"]);
        assert.deepEqual(await withHeaders({ ...signedIn, INTERNAL_API_KEY: "app-test-kez" }), [401, "Unauthorized"]);
        assert.deepEqual(await withHeaders({ INTERNAL_API_KEY }), [401, "X-User-Id header required"]);
        assert.deepEqual(await withHeaders({ INTERNAL_API_KEY, "X-User-Id": "42" }), [401, "X-User-Id header required"]);
      }
    }));

  it("refuse an unusable order before a use case or another service is asked", () =>
    withServer(appWith(), async (base) => {
      const post = (body: unknown, headers: Record<string, string> = {}) =>
        refusal(base, ORDERS, { method: "POST", headers: { ...signedIn, ...headers }, body: JSON.stringify(body) });
      const invalid = "Valid elementSymbol and numeric quantity (0.0001–1000000 g, at most 4 decimals) are required.";
      for (const body of [
        {},
        { elementSymbol: "Fe" },
        { elementSymbol: "IRON", quantity: 1 },
        { elementSymbol: "Fe", quantity: "1" },
        { elementSymbol: "Fe", quantity: 0 },
        { elementSymbol: "Fe", quantity: 1.00001 },
        { elementSymbol: "Fe", quantity: 1, compoundSlug: "../stock" },
      ]) {
        assert.deepEqual(await post(body), [400, invalid], JSON.stringify(body));
      }
      const order = { elementSymbol: "Au", quantity: 1 };
      assert.deepEqual(await post(order, { "Idempotency-Key": "not-a-uuid" }), [400, "Idempotency-Key must be a UUID."]);
    }));

  it("never look up a malformed id", () =>
    withServer(appWith(), async (base) => {
      assert.deepEqual(await refusal(base, `${ORDERS}/42`, { headers: signedIn }), [404, "Order not found"]);
      const cancel = { method: "POST", headers: signedIn };
      assert.deepEqual(await refusal(base, `${ORDERS}/42/cancel`, cancel), [404, "Order not found"]);
    }));

  it("bound what a search may ask for", () =>
    withServer(appWith(), async (base) => {
      const paging = [400, "page and pageSize must be positive integers; pageSize is at most 100."];
      for (const query of ["page=0", "page=1.5", "page=x", "page=1000001", "pageSize=0", "pageSize=101"]) {
        assert.deepEqual(await refusal(base, `${ORDERS}/search?${query}`, { headers: signedIn }), paging, query);
      }
      const long = await refusal(base, `${ORDERS}/search?q=${"a".repeat(65)}`, { headers: signedIn });
      assert.deepEqual(long, [400, "q must be at most 64 characters."]);
    }));
});

describe("the operator endpoints", () => {
  it("say 503 when a dependency is down, but stay alive", () =>
    withServer(appWith("Unhealthy"), async (base) => {
      for (const path of ["/health", "/health/ready"]) {
        const response = await fetch(base + path);
        assert.equal(response.status, 503);
        assert.equal(response.headers.get("retry-after"), "5");
        assert.deepEqual(await response.json(), {
          status: "Unhealthy",
          checks: [{ name: "PostgreSQL", ok: false, ms: 1 }],
        });
      }
      assert.equal((await fetch(`${base}/health/live`)).status, 200);
    }));

  it("answer without a key, and an unknown path is a JSON 404", () =>
    withServer(appWith(), async (base) => {
      for (const path of ["/health", "/health/ready", "/health/live", "/info", "/api/v1"]) {
        assert.equal((await fetch(base + path)).status, 200, path);
      }
      assert.deepEqual(await refusal(base, "/nothing-here"), [404, "Not found."]);
    }));
});

describe("keysMatch", () => {
  it("takes only the exact key, and never an empty one", () => {
    assert.equal(keysMatch("abc", "abc"), true);
    for (const wrong of ["abd", "ab", "abcd", "", undefined]) assert.equal(keysMatch(wrong, "abc"), false);
    assert.equal(keysMatch("", ""), false);
  });
});
