import assert from "node:assert/strict";
import { afterEach, describe, it } from "node:test";
import { parseCompoundSlug, parseCustomerId, parseElementSymbol } from "../domain/ids.js";
import { HttpMarket, HttpWallets } from "./siblingServices.js";

const AU = parseElementSymbol("au")!;
const SLUG = parseCompoundSlug("auric-chloride")!;
const CUSTOMER = parseCustomerId("550e8400-e29b-41d4-a716-446655440000")!;

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
});

/** Answers by URL; anything else is a network failure. Returns the requests that were made. */
function siblings(answers: Record<string, unknown>) {
  const requests: { url: string; headers: unknown }[] = [];
  globalThis.fetch = (async (url: string, init?: RequestInit) => {
    requests.push({ url, headers: init?.headers });
    init?.signal?.throwIfAborted();
    if (!(url in answers)) throw new TypeError("fetch failed");
    const answer = answers[url];
    return answer instanceof Response ? answer : Response.json(answer);
  }) as typeof fetch;
  return requests;
}

/** What a service sends that says nothing about the thing asked for. */
const noAnswers: Record<string, () => Response> = {
  "an error of its own": () => Response.json({ last: 1, ask: 1, availableGrams: 1, priceMult: 1 }, { status: 500 }),
  "its database is away": () => new Response("{}", { status: 503 }),
  "too many requests": () => new Response("{}", { status: 429 }),
  "a refusal to talk to us": () => new Response("{}", { status: 401 }),
  "a page from something in between": () => new Response("<html>"),
};

describe("HttpMarket", () => {
  const market = new HttpMarket({ catalog: "http://catalog", inventory: "http://inventory", compound: "http://compound" });
  const TICKER = "http://catalog/api/v1/elements/AU/ticker";
  const STOCK = "http://inventory/api/v1/stock/AU";
  const COMPOUND = "http://compound/api/v1/compounds/auric-chloride";
  const quote = async (answers: Record<string, unknown>) => {
    siblings(answers);
    const result = await market.quote(AU);
    return typeof result === "string" ? result : [result.ask.toNumber(), result.last.toNumber(), result.available.toNumber()];
  };

  it("takes prices from the catalogue and grams from the inventory, in either casing", async () => {
    const ticker = { ask: 100.8, last: 100, availableStock: 5 };
    assert.deepEqual(await quote({ [TICKER]: ticker, [STOCK]: { availableGrams: 1000 } }), [100.8, 100, 1000]);
    const pascal = { Ask: 100.8, Last: 100, AvailableStock: 5 };
    assert.deepEqual(await quote({ [TICKER]: pascal, [STOCK]: { AvailableGrams: 0 } }), [100.8, 100, 0]);
  });

  it("has nothing for sale without an ask price or a stock figure, whether or not the inventory answers", async () => {
    assert.deepEqual(await quote({ [TICKER]: { ask: null, last: 1 }, [STOCK]: { availableGrams: 9 } }), [1, 1, 0]);
    assert.deepEqual(await quote({ [TICKER]: { ask: null, last: 1 } }), [1, 1, 0]);
    assert.deepEqual(await quote({ [TICKER]: { ask: 2, last: 1, availableStock: 5 }, [STOCK]: {} }), [2, 1, 0]);
  });

  it("has no price for a symbol the catalogue does not know or gives no positive last price", async () => {
    assert.equal(await quote({ [TICKER]: new Response("{}", { status: 404 }) }), "no-price");
    for (const last of [null, 0, -1, "a lot"]) assert.equal(await quote({ [TICKER]: { ask: 2, last } }), "no-price");
  });

  it("is unavailable, not without a price or stock, while catalogue or inventory gives no answer", async () => {
    const [ticker, stock] = [{ ask: 2, last: 1, availableStock: 5 }, { availableGrams: 9 }];
    assert.equal(await quote({ [STOCK]: stock }), "unavailable", "catalogue away");
    assert.equal(await quote({ [TICKER]: ticker }), "unavailable", "inventory away");
    for (const [name, noAnswer] of Object.entries(noAnswers)) {
      assert.equal(await quote({ [TICKER]: noAnswer(), [STOCK]: stock }), "unavailable", `catalogue: ${name}`);
      assert.equal(await quote({ [TICKER]: ticker, [STOCK]: noAnswer() }), "unavailable", `inventory: ${name}`);
    }
  });

  it("is unavailable when an answer takes too long", async (t) => {
    const limits: number[] = [];
    t.mock.method(AbortSignal, "timeout", (ms: number) => {
      limits.push(ms);
      return AbortSignal.abort(new DOMException("too slow", "TimeoutError"));
    });
    assert.equal(await quote({ [TICKER]: { ask: 2, last: 1 }, [STOCK]: { availableGrams: 9 } }), "unavailable");
    assert.deepEqual(limits, [5000, 5000]);
  });

  it("knows a compound only with a positive multiplier", async () => {
    const compound = { slug: "auric-chloride", formula: "AuCl3", elementSymbol: "Au", priceMult: 1.45 };
    siblings({ [COMPOUND]: compound });
    const found = await market.compound(SLUG);
    assert(typeof found !== "string");
    assert.deepEqual({ ...found, priceMult: found.priceMult.toNumber() }, {
      slug: "auric-chloride",
      formula: "AuCl3",
      parentSymbol: "Au",
      priceMult: 1.45,
    });
    for (const answer of [{ ...compound, priceMult: 0 }, { ...compound, priceMult: null }, new Response(null, { status: 404 })]) {
      siblings({ [COMPOUND]: answer });
      assert.equal(await market.compound(SLUG), "unknown");
    }
  });

  it("does not take a silent compound-service for an unknown compound", async () => {
    siblings({});
    assert.equal(await market.compound(SLUG), "unavailable");
    for (const [name, noAnswer] of Object.entries(noAnswers)) {
      siblings({ [COMPOUND]: noAnswer() });
      assert.equal(await market.compound(SLUG), "unavailable", name);
    }
  });
});

describe("HttpWallets", () => {
  const wallets = new HttpWallets("http://wallet", "the-key");
  const WALLET = "http://wallet/api/v1/me/wallet";

  it("asks for the customer's own wallet with the internal key", async () => {
    const requests = siblings({ [WALLET]: { balanceElx: 12.3456 } });
    assert.equal((await wallets.balanceOf(CUSTOMER))?.toNumber(), 12.3456);
    assert.deepEqual(requests, [{ url: WALLET, headers: { INTERNAL_API_KEY: "the-key", "X-User-Id": CUSTOMER } }]);
  });

  it("says unknown, not zero, when the wallet gives no usable balance", async () => {
    const down = new Response("{}", { status: 503 });
    for (const answers of [{}, { [WALLET]: down }, { [WALLET]: {} }, { [WALLET]: null }, { [WALLET]: { balanceElx: "?" } }]) {
      siblings(answers);
      assert.equal(await wallets.balanceOf(CUSTOMER), null);
    }
    siblings({ [WALLET]: { balanceElx: 0 } });
    assert.equal((await wallets.balanceOf(CUSTOMER))?.toNumber(), 0);
  });
});
