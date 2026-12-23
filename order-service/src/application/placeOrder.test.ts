import assert from "node:assert/strict";
import { beforeEach, describe, it } from "node:test";
import { Grams, Kredi } from "../domain/amounts.js";
import { Decimal } from "../domain/decimal.js";
import { parseCompoundSlug, parseElementSymbol } from "../domain/ids.js";
import type { Compound } from "../domain/product.js";
import { InMemoryOrders } from "../testing/inMemoryOrders.js";
import { CREDIT_LIMIT, newCustomerId, newOrderId } from "../testing/orders.js";
import { PlaceOrder, type PlaceOrderCommand } from "./placeOrder.js";
import type { Market, Quote } from "./ports.js";

const decimal = (value: number) => Decimal.parse(value)!;
const NOW = new Date("2026-12-01T10:00:00Z");
const CHLORIDE = parseCompoundSlug("auric-chloride")!;
const GOLD_QUOTE: Quote = { ask: decimal(100.8), last: decimal(100), available: Grams.of(1000) };
const AURIC_CHLORIDE: Compound = { slug: CHLORIDE, formula: "AuCl3", parentSymbol: "Au", priceMult: decimal(1.45) };

describe("PlaceOrder", () => {
  let orders: InMemoryOrders;
  let quote: Awaited<ReturnType<Market["quote"]>>;
  let compound: Awaited<ReturnType<Market["compound"]>>;
  let balance: Kredi | null;
  let creditLimit: Kredi;
  let questions: string[];

  beforeEach(() => {
    orders = new InMemoryOrders();
    quote = GOLD_QUOTE;
    compound = AURIC_CHLORIDE;
    balance = Kredi.of(10_000);
    creditLimit = CREDIT_LIMIT;
    questions = [];
  });

  const place = (command: PlaceOrderCommand, store = orders) => {
    const market = {
      quote: async (symbol: string) => (questions.push(`quote ${symbol}`), quote),
      compound: async (slug: string) => (questions.push(`compound ${slug}`), compound),
    };
    const wallets = { balanceOf: async () => (questions.push("balance"), balance) };
    return new PlaceOrder(store, market, wallets, creditLimit, () => NOW).execute(command);
  };
  const gold = (overrides: Partial<PlaceOrderCommand> = {}): PlaceOrderCommand => ({
    idempotencyKey: newOrderId(),
    customerId: newCustomerId(),
    elementSymbol: parseElementSymbol("Au")!,
    quantity: Grams.of(10),
    compoundSlug: null,
    ...overrides,
  });

  it("stores the order under the key, priced at the ask, and announces it", async () => {
    const command = gold();
    const outcome = await place(command);
    assert(outcome.kind === "accepted");
    assert.deepEqual(outcome.order.facts, {
      id: command.idempotencyKey,
      customerId: command.customerId,
      elementSymbol: "AU",
      quantity: Grams.of(10),
      totalPrice: Kredi.of(1008),
      compoundSlug: null,
      compoundFormula: null,
      productLabel: "AU",
      placedAt: NOW,
    });
    assert.equal(orders.statusOf(command.idempotencyKey!), "Submitted");
    assert.deepEqual(orders.eventsOf(command.idempotencyKey!), ["StatusChanged", "OrderPlaced"]);
  });

  it("prices a compound with its multiplier", async () => {
    const outcome = await place(gold({ compoundSlug: CHLORIDE }));
    assert(outcome.kind === "accepted");
    assert.deepEqual(outcome.order.facts.totalPrice, Kredi.of(1461.6));
    assert.equal(outcome.order.facts.productLabel, "AuCl3 · AU");
  });

  it("gives an order without a key an id of its own every time", async () => {
    const command = gold({ idempotencyKey: null });
    const [first, second] = [await place(command), await place(command)];
    assert(first.kind === "accepted" && second.kind === "accepted");
    assert.notEqual(first.order.facts.id, second.order.facts.id);
  });

  it("answers a repeated key from its own records, without asking another service", async () => {
    const command = gold();
    await place(command);
    questions = [];
    quote = compound = "unavailable";
    const repeat = await place({ ...command, compoundSlug: parseCompoundSlug("elemental-au") });
    assert(repeat.kind === "replayed");
    assert.equal(repeat.order.facts.id, command.idempotencyKey);
    assert.deepEqual(questions, []);
  });

  it("asks no other service when its own store cannot be reached, with a key or without", async () => {
    class StoreAway extends InMemoryOrders {
      override find(): Promise<never> {
        return Promise.reject(new Error("store away"));
      }
    }
    for (const command of [gold(), gold({ idempotencyKey: null })]) {
      await assert.rejects(place(command, new StoreAway()), /store away/);
    }
    assert.deepEqual(questions, []);
  });

  it("does not hand out an order when the key now asks for something else", async () => {
    const command = gold();
    await place(command);
    for (const change of [
      { quantity: Grams.of(10.0001) },
      { elementSymbol: parseElementSymbol("Fe")! },
      { compoundSlug: CHLORIDE },
      { customerId: newCustomerId() },
    ]) {
      assert.deepEqual(await place({ ...command, ...change }), { kind: "key-reused" });
    }
  });

  it("answers like a repeat when a concurrent request stored the key first", async () => {
    // The first look finds nothing; by the time this request stores, the other one has.
    class RacedOrders extends InMemoryOrders {
      looked = false;
      override async find(orderId: Parameters<InMemoryOrders["find"]>[0]) {
        if (this.looked) return super.find(orderId);
        this.looked = true;
        return null;
      }
    }
    const raced = new RacedOrders();
    const command = gold();
    assert.equal((await place(command, raced)).kind, "accepted");
    raced.looked = false;
    assert.equal((await place(command, raced)).kind, "replayed");
    raced.looked = false;
    assert.equal((await place({ ...command, customerId: newCustomerId() }, raced)).kind, "key-reused");
    assert.deepEqual(raced.eventsOf(command.idempotencyKey!), ["StatusChanged", "OrderPlaced"]);
  });

  describe("refuses without storing", () => {
    const refusals: [string, () => void, Partial<PlaceOrderCommand>, object][] = [
      ["no market price", () => (quote = "no-price"), {}, { kind: "no-market-price" }],
      ["a price or stock nobody can tell right now", () => (quote = "unavailable"), {}, { kind: "market-unavailable" }],
      ["a compound nobody can tell right now", () => (compound = "unavailable"), { compoundSlug: CHLORIDE },
        { kind: "market-unavailable" }],
      ["more than there is for sale", () => (quote = { ...GOLD_QUOTE, available: Grams.of(9.9999) }), {},
        { kind: "insufficient-stock", available: Grams.of(9.9999) }],
      ["an unknown compound", () => (compound = "unknown"), { compoundSlug: CHLORIDE }, { kind: "unknown-compound" }],
      ["a compound of another element", () => (compound = { ...AURIC_CHLORIDE, parentSymbol: "H" }), { compoundSlug: CHLORIDE },
        { kind: "unknown-compound" }],
      ["a total above the credit limit", () => {}, { quantity: Grams.of(500) },
        { kind: "total-not-allowed", limit: Kredi.of(50_000) }],
      ["a total above another credit limit", () => (creditLimit = Kredi.of(1007.9999)), {},
        { kind: "total-not-allowed", limit: Kredi.of(1007.9999) }],
      ["a total that rounds to nothing", () => (quote = { ...GOLD_QUOTE, ask: decimal(0.0001) }), { quantity: Grams.of(0.0001) },
        { kind: "total-not-allowed", limit: Kredi.of(50_000) }],
      ["more than the balance", () => (balance = Kredi.of(1007.9999)), {},
        { kind: "insufficient-credits", balance: Kredi.of(1007.9999), required: Kredi.of(1008) }],
    ];
    for (const [name, arrange, change, expected] of refusals) {
      it(name, async () => {
        arrange();
        const command = gold(change);
        assert.deepEqual(await place(command), expected);
        assert.equal(orders.statusOf(command.idempotencyKey!), undefined);
      });
    }
  });

  it("accepts exactly what is for sale and exactly what the customer has", async () => {
    quote = { ...GOLD_QUOTE, available: Grams.of(10) };
    balance = Kredi.of(1008);
    assert.equal((await place(gold())).kind, "accepted");
  });

  it("leaves an unknown balance to the payment step", async () => {
    balance = null;
    assert.equal((await place(gold())).kind, "accepted");
  });
});
