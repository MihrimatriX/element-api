import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  appendLedgerPage,
  canCancelOrder,
  describeLedgerEntry,
  describeProduct,
  filterBoard,
  formatChange,
  holdingValue,
  isOrderNotCancellable,
  ledgerKindLabel,
  maskApiKey,
  mergeLedgerHead,
  nextSort,
  orderProgress,
  orderTone,
  quoteFor,
  replaceOrder,
  saleProblem,
  sortBoard,
  summarizeCart,
  trendOf,
  webhookUrlProblem,
} from "../src/components/commerce/model.ts";
import { ApiHttpError } from "../src/lib/http.ts";
import { STATIC_ELEMENTS } from "../src/services/elementData.ts";

const board = [
  { symbol: "Fe", last: 0.4, bid: 0.39, ask: 0.41, change24hPct: -1.5, availableStock: 5 },
  { symbol: "Au", last: 74, bid: 73, ask: 75, change24hPct: 2, availableStock: 1000 },
  { symbol: "Na", last: 0.9, bid: 0.89, ask: 0.93, change24hPct: null },
];

describe("quote board", () => {
  it("sorts symbols A→Z first and numbers high→low first, flipping on a second click", () => {
    const bySymbol = { key: "symbol", direction: "asc" };
    assert.deepEqual(nextSort(bySymbol, "last"), { key: "last", direction: "desc" });
    assert.deepEqual(nextSort(bySymbol, "symbol"), { key: "symbol", direction: "desc" });
    assert.deepEqual(sortBoard(board, bySymbol).map((row) => row.symbol), ["Au", "Fe", "Na"]);
    assert.deepEqual(
      sortBoard(board, { key: "change24hPct", direction: "desc" }).map((row) => row.symbol),
      ["Au", "Fe", "Na"],
      "a missing change sorts last when descending",
    );
  });

  it("filters by symbol or Turkish-folded element name", () => {
    assert.deepEqual(filterBoard(board, "altin", STATIC_ELEMENTS).map((row) => row.symbol), ["Au"]);
    assert.deepEqual(filterBoard(board, "fe", STATIC_ELEMENTS).map((row) => row.symbol), ["Fe"]);
    assert.equal(filterBoard(board, "", STATIC_ELEMENTS).length, 3);
  });

  it("formats signed Turkish percentages and trends", () => {
    assert.equal(formatChange(1.234), "+%1,23");
    assert.equal(formatChange(-0.4), "-%0,40");
    assert.equal(formatChange(null), "—");
    assert.equal(trendOf(0), "flat");
    assert.equal(trendOf(-2), "down");
  });
});

describe("holdings and orders", () => {
  it("describes elemental and compound products from API rows", () => {
    assert.deepEqual(
      describeProduct(STATIC_ELEMENTS, { symbol: "AU", compoundSlug: "elemental", productLabel: "AU" }),
      { symbol: "Au", formula: "Au", elementName: "Altın", elemental: true },
    );
    assert.equal(
      describeProduct(STATIC_ELEMENTS, { symbol: "NA", compoundSlug: "nacl", productLabel: "NaCl · NA" }).formula,
      "NaCl",
    );
    assert.equal(describeProduct(STATIC_ELEMENTS, { symbol: "NA", compoundFormula: "NaCl" }).elemental, false);
  });

  it("values holdings at bid × multiplier and blocks impossible sales", () => {
    assert.equal(holdingValue({ grams: 10, multiplier: 0.5 }, 2), 10);
    assert.equal(holdingValue({ grams: 10, multiplier: null }, 2), null);
    assert.equal(saleProblem(1, undefined), "Bu ürün kasanda yok.");
    assert.equal(saleProblem(0, { grams: 2 }), "Gram girin.");
    assert.match(saleProblem(3, { grams: 2 }), /en fazla 2 g/);
    assert.equal(saleProblem(2, { grams: 2 }), null);
  });

  it("maps saga statuses to progress and badge tones", () => {
    assert.equal(orderProgress("Submitted"), 1);
    assert.equal(orderProgress("Completed"), 4);
    assert.equal(orderProgress("Compensated"), 0);
    assert.equal(orderTone("Shipping"), "info");
    assert.equal(orderTone("Failed"), "destructive");
    assert.equal(orderTone("Completed"), "success");
  });

  it("offers cancel only before the order is handed to shipment", () => {
    assert.equal(canCancelOrder("Submitted"), true);
    assert.equal(canCancelOrder("StockReserved"), true);
    for (const status of ["Shipping", "Completed", "Failed", "Compensated", "Unknown"])
      assert.equal(canCancelOrder(status), false, status);
  });

  it("tells a too-late cancel (409 ORDER_NOT_CANCELLABLE) from every other failure", () => {
    const refused = { reason: "ORDER_NOT_CANCELLABLE", orderStatus: "Shipping" };
    assert.equal(isOrderNotCancellable(new ApiHttpError(409, refused)), true);
    assert.equal(isOrderNotCancellable(new ApiHttpError(409, { reason: "OTHER" })), false);
    assert.equal(isOrderNotCancellable(new ApiHttpError(409, "Conflict")), false);
    assert.equal(isOrderNotCancellable(new ApiHttpError(409, null)), false);
    assert.equal(isOrderNotCancellable(new ApiHttpError(404, refused)), false);
    assert.equal(isOrderNotCancellable(new TypeError("Failed to fetch")), false);
  });

  it("swaps a cancelled order into its own row and keeps the order of the list", () => {
    const rows = [
      { id: "a", status: "Completed" },
      { id: "b", status: "Submitted" },
      { id: "c", status: "Shipping" },
    ];
    const stopped = { id: "b", status: "Failed" };
    assert.deepEqual(replaceOrder(rows, stopped), [rows[0], stopped, rows[2]]);
    assert.deepEqual(replaceOrder(rows, { id: "z", status: "Failed" }), rows);
  });
});

describe("ledger", () => {
  const line = (id, overrides = {}) => ({
    id,
    kind: "buy",
    deltaElx: -10,
    symbol: "FE",
    grams: 1,
    orderId: null,
    compoundSlug: null,
    createdAt: "2026-11-30T10:00:15.123456Z",
    ...overrides,
  });

  it("names the four kinds in Turkish and shows an unknown kind as it came", () => {
    assert.equal(ledgerKindLabel("grant"), "Hoş geldin kredisi");
    assert.equal(ledgerKindLabel("buy"), "Alış");
    assert.equal(ledgerKindLabel("refund"), "İade");
    assert.equal(ledgerKindLabel("sell"), "Satış");
    assert.equal(ledgerKindLabel("transfer"), "transfer");
  });

  it("describes a grant without a product", () => {
    const info = describeLedgerEntry(
      line("g", { kind: "grant", symbol: null, grams: null, deltaElx: 1000 }),
      STATIC_ELEMENTS,
      [],
    );
    assert.deepEqual(info, { label: "Hoş geldin kredisi", product: null, note: null });
  });

  it("takes a purchase's compound from its order and falls back to the element", () => {
    const orderId = "0a0a0a0a-1111-4222-8333-444444444444";
    const purchase = line("b", { symbol: "NA", orderId });

    const known = describeLedgerEntry(purchase, STATIC_ELEMENTS, [
      { id: orderId, compoundFormula: "NaCl" },
    ]);
    assert.equal(known.label, "Alış");
    assert.equal(known.product.formula, "NaCl");
    assert.equal(known.product.elementName, "Sodyum");
    assert.equal(known.note, "Sipariş #0a0a0a0a");

    const older = describeLedgerEntry(purchase, STATIC_ELEMENTS, []);
    assert.equal(older.product.formula, "Na");
    assert.equal(older.note, "Sipariş #0a0a0a0a");
  });

  it("notes the compound of a sale by its slug and nothing for the plain element", () => {
    const compound = describeLedgerEntry(
      line("s", { kind: "sell", symbol: "NA", compoundSlug: "sodium-chloride", deltaElx: 7 }),
      STATIC_ELEMENTS,
      [],
    );
    assert.equal(compound.label, "Satış");
    assert.equal(compound.product.formula, "Na");
    assert.equal(compound.note, "sodium-chloride");

    const plain = describeLedgerEntry(
      line("s", { kind: "sell", symbol: "AU", compoundSlug: "elemental", deltaElx: 25 }),
      STATIC_ELEMENTS,
      [],
    );
    assert.equal(plain.product.formula, "Au");
    assert.equal(plain.note, null);
  });

  it("puts new lines on top once and keeps the cursor of the pages already loaded", () => {
    const shown = { rows: [line("c"), line("b"), line("a")], nextCursor: "older-than-a" };
    const head = { rows: [line("e"), line("d"), line("c")], nextCursor: "older-than-c" };

    const merged = mergeLedgerHead(shown, head);

    assert.deepEqual(merged.rows.map((row) => row.id), ["e", "d", "c", "b", "a"]);
    assert.equal(merged.nextCursor, "older-than-a");
    assert.deepEqual(mergeLedgerHead(shown, { rows: [line("c"), line("b")], nextCursor: "x" }), shown);
  });

  it("starts over from the fresh page when it shares nothing with the list", () => {
    const shown = { rows: [line("b"), line("a")], nextCursor: null };
    const head = { rows: [line("z"), line("y")], nextCursor: "older-than-y" };

    assert.equal(mergeLedgerHead(shown, head), head);
    assert.equal(mergeLedgerHead({ rows: [], nextCursor: null }, head), head);
    // An emptied ledger (the account's data was erased) empties the list too.
    assert.deepEqual(mergeLedgerHead(shown, { rows: [], nextCursor: null }), { rows: [], nextCursor: null });
  });

  it("adds an older page below without repeating a line and takes its cursor", () => {
    const appended = appendLedgerPage([line("c"), line("b")], {
      rows: [line("b"), line("a")],
      nextCursor: null,
    });

    assert.deepEqual(appended.rows.map((row) => row.id), ["c", "b", "a"]);
    assert.equal(appended.nextCursor, null);
  });
});

describe("cart and account", () => {
  it("prices lines at ask × multiplier and flags grams over stock per element", () => {
    const quoteOf = (symbol) => quoteFor(board, STATIC_ELEMENTS, symbol);
    assert.deepEqual(quoteFor(board, STATIC_ELEMENTS, "XX"), { ask: 0, stock: 0 });
    const cart = [
      { symbol: "Fe", slug: "elemental-fe", qty: 3, formula: "Fe", label: "Demir", priceMult: 1 },
      { symbol: "Fe", slug: "steel", qty: 3, formula: "Fe", label: "Çelik", priceMult: 2 },
      { symbol: "Zz", slug: "x", qty: 1, formula: "Zz", label: "?", priceMult: 1 },
    ];
    const summary = summarizeCart(cart, STATIC_ELEMENTS, quoteOf);
    assert.equal(summary.lines.length, 2, "unknown elements are left out");
    assert.ok(Math.abs(summary.subtotal - (3 * 0.41 + 3 * 0.82)) < 1e-9);
    assert.equal(summary.overStock, true, "3 g + 3 g of Fe exceeds 5 g stock");
    assert.equal(summarizeCart(cart.slice(0, 1), STATIC_ELEMENTS, quoteOf).overStock, false);
  });

  it("masks keys like the server and only accepts https webhooks", () => {
    assert.equal(maskApiKey("ele_live_1234567890abcdef"), "ele_live_1234...cdef");
    assert.equal(webhookUrlProblem("https://example.com/hook"), null);
    assert.equal(webhookUrlProblem("http://example.com"), "Adres https:// ile başlamalı.");
    assert.equal(webhookUrlProblem(""), "Adres girin.");
    assert.match(webhookUrlProblem("not a url"), /Geçerli bir adres/);
  });
});
