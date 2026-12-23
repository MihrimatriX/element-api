// The public contract of /api/v1/orders (status codes and JSON), over HTTP on a real PostgreSQL. Only the
// sibling services are played by the test, at the network edge: a stub of the global fetch.
import "../testing/quiet.js";
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import type { Server } from "node:http";
import { after, before, beforeEach, describe, it } from "node:test";
import { createApp } from "../app.js";
import { OrderQueries } from "../application/orderQueries.js";
import { OrderSaga } from "../application/orderSaga.js";
import { PlaceOrder } from "../application/placeOrder.js";
import { PgOrderReader } from "../db/orderReader.js";
import { PgOrderStore } from "../db/orderStore.js";
import { createPool } from "../db/pool.js";
import { initDb } from "../db/schema.js";
import { Kredi } from "../domain/amounts.js";
import { HttpMarket, HttpWallets } from "../services/siblingServices.js";
import { CREDIT_LIMIT } from "../testing/orders.js";
import { SAGA_TIMEOUTS, startTestDatabase, waitForLockWaiters } from "../testing/postgres.js";

const INTERNAL_API_KEY = "contract-test-key";

const database = await startTestDatabase();

describe("orders API contract", { skip: !database && "needs Docker or DATABASE_URL" }, () => {
  if (!database) return;
  const pool = createPool(database.url);
  const store = new PgOrderStore(pool, SAGA_TIMEOUTS);
  const market = new HttpMarket({ catalog: "http://catalog", inventory: "http://inventory", compound: "http://compound" });
  const listen = (creditLimit: Kredi) =>
    createApp({
      placeOrder: new PlaceOrder(store, market, new HttpWallets("http://wallet", INTERNAL_API_KEY), creditLimit),
      orderSaga: new OrderSaga(store, creditLimit),
      orderQueries: new OrderQueries(new PgOrderReader(pool)),
      internalApiKey: INTERNAL_API_KEY,
      checkHealth: async () => ({ status: "Healthy", checks: [] }),
    }).listen(0, "127.0.0.1");
  const urlOf = async (server: Server) => {
    if (!server.listening) await once(server, "listening");
    const address = server.address();
    assert(address && typeof address === "object");
    return `http://127.0.0.1:${address.port}/api/v1/orders`;
  };
  const realFetch = globalThis.fetch;
  const server = listen(CREDIT_LIMIT);
  let base = "";

  /** What each sibling service answers: a body, or a whole response; undefined = the service is away. */
  interface Siblings {
    ticker?: object;
    stock?: object;
    compound?: object;
    wallet?: object;
  }
  const missing = () => Response.json({ title: "Not Found" }, { status: 404 });
  const broken = () => Response.json({ title: "Internal Server Error" }, { status: 500 });
  const healthy: Siblings = {
    ticker: { symbol: "Au", last: 100, bid: 99.2, ask: 100.8, availableStock: 5 },
    stock: { symbol: "AU", availableGrams: 1000 },
    compound: { slug: "auric-chloride", formula: "AuCl3", elementSymbol: "Au", priceMult: 1.45 },
    wallet: { balanceElx: 10_000, currency: "KREDI" },
  };
  let siblings: Siblings = healthy;

  before(async () => {
    await initDb(pool);
    base = await urlOf(server);
    globalThis.fetch = (async (input: string | URL | Request) => {
      const { pathname } = new URL(String(input));
      const body = pathname.endsWith("/ticker")
        ? siblings.ticker
        : pathname.startsWith("/api/v1/stock/")
          ? siblings.stock
          : pathname.startsWith("/api/v1/compounds/")
            ? siblings.compound
            : siblings.wallet;
      if (!body) throw new TypeError("fetch failed");
      return body instanceof Response ? body : Response.json(body);
    }) as typeof fetch;
  });
  after(async () => {
    globalThis.fetch = realFetch;
    server.close();
    await pool.end();
    await database.close();
  });
  beforeEach(() => {
    siblings = healthy;
  });

  type Json = Record<string, unknown>;
  const call = async (
    customer: string,
    method: string,
    path: string,
    body?: object,
    headers: Record<string, string> = {},
  ) => {
    const response = await realFetch(base + path, {
      method,
      headers: {
        INTERNAL_API_KEY,
        "X-User-Id": customer,
        "Content-Type": "application/json",
        ...headers,
      },
      body: body && JSON.stringify(body),
    });
    const retryAfter = response.headers.get("retry-after");
    return { status: response.status, retryAfter, body: (await response.json()) as Json };
  };
  const post = (customer: string, body: object, key?: string) =>
    call(customer, "POST", "", body, key ? { "Idempotency-Key": key } : {});

  const problem = (status: number, title: string, detail: string, extra: object = {}) => ({
    type: `https://httpstatuses.com/${status}`,
    title,
    status,
    detail,
    error: detail,
    ...extra,
  });
  const withoutTime = ({ createdAt, ...rest }: Json) => {
    assert.match(String(createdAt), /^\d{4}-\d{2}-\d{2}T.*Z$/);
    return rest;
  };

  it("accepts an element order with 202, its price and the quote behind it", async () => {
    const customer = randomUUID();
    const accepted = await post(customer, { elementSymbol: "au", quantity: 2.5 });
    assert.equal(accepted.status, 202);
    const { id, ...rest } = withoutTime(accepted.body);
    assert.match(String(id), /^[0-9a-f-]{36}$/);
    assert.deepEqual(rest, {
      customerId: customer,
      elementSymbol: "AU",
      quantity: 2.5,
      totalPrice: 252,
      ask: 100.8,
      last: 100,
      priceMult: 1,
      compoundSlug: null,
      compoundFormula: null,
      productLabel: "AU",
      status: "Submitted",
    });

    const stored = await call(customer, "GET", `/${id}`);
    assert.equal(stored.status, 200);
    assert.deepEqual(withoutTime(stored.body), {
      id,
      customerId: customer,
      elementSymbol: "AU",
      quantity: 2.5,
      totalPrice: 252,
      status: "Submitted",
      trackingNumber: null,
      compoundSlug: null,
      compoundFormula: null,
      productLabel: "AU",
    });
  });

  it("prices a compound with its multiplier and names it", async () => {
    const accepted = await post(randomUUID(), {
      elementSymbol: "Au",
      quantity: 10,
      compoundSlug: "auric-chloride",
    });
    assert.equal(accepted.status, 202);
    assert.equal(accepted.body.totalPrice, 1461.6);
    assert.equal(accepted.body.priceMult, 1.45);
    assert.equal(accepted.body.compoundSlug, "auric-chloride");
    assert.equal(accepted.body.compoundFormula, "AuCl3");
    assert.equal(accepted.body.productLabel, "AuCl3 · AU");
  });

  it("rounds a price tie up, where binary floating point fell just below it", async () => {
    // 31.1169 × 0.7 × 65 = 1415.81895 exactly; as doubles the product is 1415.8189499999999.
    siblings = {
      ...healthy,
      ticker: { last: 31, ask: 31.1169 },
      compound: { ...healthy.compound, priceMult: 0.7 },
    };
    const order = { elementSymbol: "Au", quantity: 65, compoundSlug: "auric-chloride" };
    assert.equal((await post(randomUUID(), order)).body.totalPrice, 1415.819);
  });

  it("answers the creation time the order is stored with", async () => {
    const customer = randomUUID();
    const accepted = await post(customer, { elementSymbol: "Au", quantity: 1 });
    const stored = await call(customer, "GET", `/${accepted.body.id}`);
    assert.equal(accepted.body.createdAt, stored.body.createdAt);
  });

  it("stores the longest compound formula compound-service can return", async () => {
    const formula = "C".repeat(40);
    siblings = { ...healthy, compound: { ...healthy.compound, formula } };
    const order = { elementSymbol: "Au", quantity: 1, compoundSlug: "auric-chloride" };
    const accepted = await post(randomUUID(), order);
    assert.equal(accepted.status, 202);
    assert.equal(accepted.body.compoundFormula, formula);
  });

  it("replays a reused Idempotency-Key with 200, also while the siblings are down and whatever the alias", async () => {
    const customer = randomUUID();
    const key = randomUUID();
    const first = await post(customer, { elementSymbol: "Au", quantity: 0.1 + 0.2 }, key.toUpperCase());
    assert.equal(first.status, 202);
    assert.equal(first.body.id, key);

    siblings = {};
    for (const compoundSlug of [undefined, null, "elemental", "au", "elemental-au"]) {
      const replay = await post(customer, { elementSymbol: "AU", quantity: 0.3, compoundSlug }, key);
      assert.equal(replay.status, 200, String(compoundSlug));
      assert.equal(replay.body.id, key);
      assert.equal(replay.body.totalPrice, first.body.totalPrice);
    }
  });

  it("refuses a key that already belongs to a different order with 409", async () => {
    const customer = randomUUID();
    const key = randomUUID();
    await post(customer, { elementSymbol: "Au", quantity: 1 }, key);
    const different: [string, object][] = [
      [customer, { elementSymbol: "Au", quantity: 1.0001 }],
      [customer, { elementSymbol: "Fe", quantity: 1 }],
      [customer, { elementSymbol: "Au", quantity: 1, compoundSlug: "auric-chloride" }],
      [randomUUID(), { elementSymbol: "Au", quantity: 1 }],
    ];
    for (const [caller, body] of different) {
      const refused = await post(caller, body, key);
      assert.equal(refused.status, 409);
      assert.deepEqual(
        refused.body,
        problem(409, "Conflict", "Idempotency-Key was already used for a different order."),
      );
    }
  });

  it("stores one order for requests that race with one key, and gives a rival customer nothing", async () => {
    const customer = randomUUID();
    const rival = randomUUID();
    const key = randomUUID();
    // Reads pass this lock and inserts wait for it, so every request finds no order and then tries to store one.
    const blocker = await pool.connect();
    await blocker.query("BEGIN");
    await blocker.query("LOCK TABLE orders IN SHARE MODE");
    const callers = [customer, customer, customer, rival];
    const racing = callers.map((caller) => post(caller, { elementSymbol: "Au", quantity: 1 }, key));
    await waitForLockWaiters(pool, callers.length);
    await blocker.query("COMMIT");
    blocker.release();
    const answers = await Promise.all(racing);

    const winner = String((await pool.query("SELECT customer_id FROM orders WHERE id = $1", [key])).rows[0].customer_id);
    const statuses = answers.map((answer, index) => `${callers[index] === winner ? "winner" : "other"} ${answer.status}`);
    assert.deepEqual(
      statuses.sort(),
      winner === rival
        ? ["other 409", "other 409", "other 409", "winner 202"]
        : ["other 409", "winner 200", "winner 200", "winner 202"],
    );
    const announced = await pool.query(
      "SELECT 1 FROM outbox_messages WHERE message_type = 'OrderSubmittedEvent' AND payload->>'orderId' = $1",
      [key],
    );
    assert.equal(announced.rowCount, 1);
  });

  it("explains every refusal and stores nothing", async () => {
    const customer = randomUUID();
    const order = { elementSymbol: "Au", quantity: 10 };
    const compoundOrder = { ...order, compoundSlug: "auric-chloride" };
    const refusals: [string, Siblings, object, number, object][] = [
      ["bad quantity", healthy, { ...order, quantity: 1.00001 }, 400,
        problem(400, "Bad Request", "Valid elementSymbol and numeric quantity (0.0001–1000000 g, at most 4 decimals) are required.")],
      ["a symbol the catalogue does not know", { ...healthy, ticker: missing() }, order, 400,
        problem(400, "Bad Request", "Could not determine market price for 'Au'.")],
      ["no last price", { ...healthy, ticker: { ask: 5, last: 0 } }, order, 400,
        problem(400, "Bad Request", "Could not determine market price for 'Au'.")],
      ["no ask price", { ...healthy, ticker: { last: 5 } }, order, 409,
        problem(409, "Conflict", "Insufficient stock.", { availableStock: 0 })],
      ["not enough on the shelf", { ...healthy, stock: { availableGrams: 9.9999 } }, order, 409,
        problem(409, "Conflict", "Insufficient stock.", { availableStock: 9.9999 })],
      ["unknown compound", { ...healthy, compound: missing() }, compoundOrder, 400,
        problem(400, "Bad Request", "Unknown compound 'auric-chloride' for 'Au'.")],
      ["another element's compound", { ...healthy, compound: { ...healthy.compound, elementSymbol: "H" } }, compoundOrder, 400,
        problem(400, "Bad Request", "Unknown compound 'auric-chloride' for 'Au'.")],
      ["compound without a parent", { ...healthy, compound: { ...healthy.compound, elementSymbol: undefined } }, compoundOrder, 400,
        problem(400, "Bad Request", "Unknown compound 'auric-chloride' for 'Au'.")],
      ["compound without a multiplier", { ...healthy, compound: { ...healthy.compound, priceMult: 0 } }, compoundOrder, 400,
        problem(400, "Bad Request", "Unknown compound 'auric-chloride' for 'Au'.")],
      ["over the credit limit", healthy, { ...order, quantity: 500 }, 400,
        problem(400, "Bad Request", "Order total must be between 0.0001 and 50000 credits.")],
      ["not enough credits", { ...healthy, wallet: { balanceElx: 1007.9999 } }, order, 402,
        problem(402, "Payment Required", "Insufficient credits", {
          reason: "INSUFFICIENT_ELX", balanceElx: 1007.9999, requiredElx: 1008,
        })],
    ];
    for (const [name, answers, body, status, expected] of refusals) {
      siblings = answers;
      const refused = await post(customer, body);
      assert.equal(refused.status, status, name);
      assert.deepEqual(refused.body, expected, name);
    }
    const orders = await call(customer, "GET", "");
    assert.deepEqual(orders.body, []);
  });

  it("answers 503 while catalogue, inventory or compound cannot be asked, and takes the same request afterwards", async () => {
    const customer = randomUUID();
    const order = { elementSymbol: "Au", quantity: 10, compoundSlug: "auric-chloride" };
    const detail = "The data cannot be read or changed right now. Try again in a few seconds.";
    const outages: [string, Siblings][] = (["ticker", "stock", "compound"] as const).flatMap((answer) => [
      [`${answer}: away`, { ...healthy, [answer]: undefined }],
      [`${answer}: failing`, { ...healthy, [answer]: broken() }],
    ]);
    for (const [name, answers] of outages) {
      const key = randomUUID();
      siblings = answers;
      const refused = await post(customer, order, key);
      assert.deepEqual([refused.status, refused.retryAfter], [503, "5"], name);
      assert.deepEqual(refused.body, problem(503, "Service Unavailable", detail), name);
      assert.equal((await call(customer, "GET", `/${key}`)).status, 404, `${name}: nothing is stored`);
      siblings = healthy;
      assert.equal((await post(customer, order, key)).status, 202, `${name}: over`);
    }
  });

  it("names the credit limit that is set", async () => {
    const strict = listen(Kredi.of(250.5));
    try {
      const refused = await realFetch(await urlOf(strict), {
        method: "POST",
        headers: { INTERNAL_API_KEY, "X-User-Id": randomUUID(), "Content-Type": "application/json" },
        body: JSON.stringify({ elementSymbol: "Au", quantity: 2.5 }),
      });
      assert.equal(refused.status, 400);
      assert.deepEqual(
        await refused.json(),
        problem(400, "Bad Request", "Order total must be between 0.0001 and 250.5 credits."),
      );
    } finally {
      strict.close();
    }
  });

  it("lets the payment step decide when the wallet cannot say the balance", async () => {
    siblings = { ...healthy, wallet: undefined };
    assert.equal((await post(randomUUID(), { elementSymbol: "Au", quantity: 1 })).status, 202);
  });

  it("lists, searches and sums only the caller's orders", async () => {
    const customer = randomUUID();
    const first = (await post(customer, { elementSymbol: "Au", quantity: 1 })).body.id;
    const second = (await post(customer, { elementSymbol: "Fe", quantity: 2 })).body.id;
    await post(randomUUID(), { elementSymbol: "Au", quantity: 3 });
    await call(customer, "POST", `/${first}/cancel`);

    const list = (await call(customer, "GET", "")).body as unknown as Json[];
    assert.deepEqual(list.map((order) => order.id), [second, first]);

    const search = async (query: string) => {
      const { body } = await call(customer, "GET", `/search?${query}`);
      return { ...body, results: (body.results as Json[]).map((order) => order.id) };
    };
    assert.deepEqual(await search(""), { count: 2, page: 1, pageSize: 20, results: [second, first] });
    assert.deepEqual(await search("pageSize=1&page=2"), { count: 2, page: 2, pageSize: 1, results: [first] });
    assert.deepEqual(await search("status=Failed"), { count: 1, page: 1, pageSize: 20, results: [first] });
    assert.deepEqual(await search("elementSymbol=fe"), { count: 1, page: 1, pageSize: 20, results: [second] });
    assert.deepEqual(await search(`q=${String(first).slice(0, 13)}`), { count: 1, page: 1, pageSize: 20, results: [first] });
    assert.deepEqual(await search("status=Unknown"), { count: 0, page: 1, pageSize: 20, results: [] });
    assert.equal((await call(customer, "GET", "/search?page=0")).status, 400);

    // A failed order was never charged or has been refunded, so it is not money spent.
    const stats = await call(customer, "GET", "/stats");
    assert.deepEqual(stats.body, { total: 2, totalSpent: 201.6, byStatus: { Failed: 1, Submitted: 1 } });
  });

  it("pages through orders of the same instant in one fixed order", async () => {
    const customer = randomUUID();
    await pool.query(
      `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status, created_at)
       SELECT gen_random_uuid(), $1, 'AU', 1, 10, 'Completed', '2026-01-01' FROM generate_series(1, 40)`,
      [customer],
    );
    const seen: string[] = [];
    for (let page = 1; page <= 8; page++) {
      const { body } = await call(customer, "GET", `/search?pageSize=5&page=${page}`);
      seen.push(...(body.results as Json[]).map((order) => String(order.id)));
    }
    assert.equal(new Set(seen).size, 40);
    assert.deepEqual(seen, [...seen].sort());
  });

  it("cancels with 200 until shipping, then answers 409; a stranger gets 404", async () => {
    const customer = randomUUID();
    const { id } = (await post(customer, { elementSymbol: "Au", quantity: 1 })).body;

    const stranger = await call(randomUUID(), "POST", `/${id}/cancel`);
    assert.equal(stranger.status, 404);
    assert.deepEqual(stranger.body, problem(404, "Not Found", "Order not found"));
    assert.equal((await call(randomUUID(), "GET", `/${id}`)).status, 404);

    for (const attempt of ["first", "repeat"]) {
      const cancelled = await call(customer, "POST", `/${id}/cancel`);
      assert.equal(cancelled.status, 200, attempt);
      assert.equal(cancelled.body.status, "Failed");
      assert.equal(cancelled.body.id, id);
    }

    const shipped = (await post(customer, { elementSymbol: "Au", quantity: 1 })).body.id;
    await pool.query("UPDATE orders SET status = 'Shipping' WHERE id = $1", [shipped]);
    const late = await call(customer, "POST", `/${shipped}/cancel`);
    assert.equal(late.status, 409);
    assert.deepEqual(
      late.body,
      problem(409, "Conflict", "Order can no longer be cancelled.", {
        reason: "ORDER_NOT_CANCELLABLE",
        orderStatus: "Shipping",
      }),
    );
  });

  it("labels an order from before product labels by its formula or symbol and grams", async () => {
    const customer = randomUUID();
    const id = randomUUID();
    await pool.query(
      `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status) VALUES ($1, $2, 'AU', 1.5, 10, 'Completed')`,
      [id, customer],
    );
    assert.equal((await call(customer, "GET", `/${id}`)).body.productLabel, "AU · 1.5 g");
  });
});
