import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { Grams, Kredi } from "./amounts.js";
import { parseCustomerId, parseElementSymbol, parseOrderId } from "./ids.js";
import {
  InvalidOrderError,
  isOrderTotalAllowed,
  Order,
  parseOrderQuantity,
  type OrderFacts,
} from "./order.js";
import type { OrderStatus, SagaEvent } from "./sagaTransitions.js";

const facts: OrderFacts = {
  id: parseOrderId("11111111-1111-4111-8111-111111111111")!,
  customerId: parseCustomerId("22222222-2222-4222-8222-222222222222")!,
  elementSymbol: parseElementSymbol("Au")!,
  quantity: Grams.of(2.5),
  totalPrice: Kredi.of(120.1234),
  compoundSlug: null,
  compoundFormula: null,
  productLabel: "AU",
  placedAt: new Date("2026-12-01T10:00:00Z"),
};

const LIMIT = Kredi.of(50_000);

const at = (status: OrderStatus, overrides: Partial<OrderFacts> = {}) =>
  Order.restore({ ...facts, ...overrides }, status, null);
const types = (order: Order) => order.events.map((event) => event.type);
const compensation = ["StockReleaseRequested", "RefundRequested"];

const stockReserved: SagaEvent = { type: "StockReservedEvent" };
const paymentProcessed: SagaEvent = { type: "PaymentProcessedEvent" };
const dispatched: SagaEvent = { type: "ShipmentDispatchedEvent", trackingNumber: "TRK-1" };

describe("Order.place", () => {
  it("starts Submitted and announces its status and itself", () => {
    const order = Order.place(facts, LIMIT);
    assert.equal(order.status, "Submitted");
    assert.deepEqual(order.events, [
      { type: "StatusChanged", status: "Submitted", reason: null },
      { type: "OrderPlaced" },
    ]);
  });

  it("allows totals above zero up to and including the credit limit", () => {
    for (const limit of [50_000, 250.5]) {
      assert.equal(isOrderTotalAllowed(Kredi.of(0.0001), Kredi.of(limit)), true);
      assert.equal(isOrderTotalAllowed(Kredi.of(limit), Kredi.of(limit)), true);
      assert.equal(isOrderTotalAllowed(Kredi.of(limit + 0.0001), Kredi.of(limit)), false);
      assert.equal(isOrderTotalAllowed(Kredi.ZERO, Kredi.of(limit)), false);
    }
  });

  it("refuses an invalid total or quantity", () => {
    for (const bad of [
      { totalPrice: Kredi.ZERO },
      { totalPrice: Kredi.of(50_000.01) },
      { quantity: Grams.ZERO },
      { quantity: Grams.of(1_000_000.0001) },
    ]) {
      assert.throws(() => Order.place({ ...facts, ...bad }, LIMIT), InvalidOrderError);
    }
  });
});

describe("parseOrderQuantity", () => {
  it("takes 0.0001 to 1,000,000 g with at most four decimals", () => {
    for (const valid of [0.0001, 1.2345, 100, 999_999.9999, 1_000_000]) {
      assert.equal(parseOrderQuantity(valid)?.toNumber(), valid);
    }
    for (const invalid of [null, "1", {}, true, Number.NaN, Number.POSITIVE_INFINITY, -1, 0, 0.00001, 1.00001, 1_000_000.0001]) {
      assert.equal(parseOrderQuantity(invalid), null, String(invalid));
    }
  });

  it("takes binary noise for the four-decimal value that was meant", () => {
    assert.equal(parseOrderQuantity(0.1 + 0.2)?.toNumber(), 0.3);
  });
});

describe("Order.cancel", () => {
  it("lets the customer cancel before shipping: fails with the reason and compensates once", () => {
    for (const status of ["Submitted", "StockReserved"] as const) {
      const order = at(status);
      assert.equal(order.cancel("customer"), "cancelled");
      assert.equal(order.status, "Failed");
      assert.equal(order.statusChanged, true);
      assert.equal(order.failureReason, "Cancelled by customer");
      assert.deepEqual(types(order), ["StatusChanged", ...compensation]);
      assert.deepEqual(order.events[0], {
        type: "StatusChanged",
        status: "Failed",
        reason: "Cancelled by customer",
        trackingNumber: null,
      });
    }
  });

  it("is too late for the customer once the order is shipping or delivered", () => {
    for (const status of ["Shipping", "Completed"] as const) {
      const order = at(status);
      assert.equal(order.cancel("customer"), "too-late");
      assert.equal(order.status, status);
      assert.equal(order.statusChanged, false);
      assert.deepEqual(order.events, []);
    }
  });

  it("stops a deleted account's order in every unfinished state, shipping included", () => {
    for (const status of ["Submitted", "StockReserved", "Shipping"] as const) {
      const order = at(status);
      assert.equal(order.cancel("account-deleted"), "cancelled");
      assert.equal(order.status, "Failed");
      assert.equal(order.failureReason, "Account deleted");
      assert.deepEqual(types(order), ["StatusChanged", ...compensation]);
    }
    const delivered = at("Completed");
    assert.equal(delivered.cancel("account-deleted"), "too-late");
    assert.deepEqual(delivered.events, []);
  });

  it("changes nothing on an order that already failed, whoever asks", () => {
    for (const by of ["customer", "account-deleted"] as const) {
      const order = at("Failed");
      assert.equal(order.cancel(by), "already-failed");
      assert.equal(order.statusChanged, false);
      assert.deepEqual(order.events, []);
    }
  });

  it("leaves a cancelled order closed to the rest of its saga", () => {
    const order = at("StockReserved");
    order.cancel("customer");
    const decided = order.events.length;

    // The wallet charged before it saw the cancellation: the late debit is refunded, not shipped.
    order.apply(paymentProcessed, LIMIT);
    assert.equal(order.status, "Failed");
    assert.deepEqual(types(order).slice(decided), ["RefundRequested"]);
    order.apply(dispatched, LIMIT);
    assert.equal(order.status, "Failed");
    assert.equal(order.trackingNumber, null);
  });
});

describe("Order.apply", () => {
  it("requests payment once stock is reserved", () => {
    const order = at("Submitted");
    order.apply(stockReserved, LIMIT);
    assert.equal(order.status, "StockReserved");
    assert.equal(order.statusChanged, true);
    assert.deepEqual(types(order), ["StatusChanged", "PaymentRequested"]);
  });

  it("fails an order above today's limit instead of requesting payment, and names the limit", () => {
    for (const [limit, reason] of [
      [50_000, "Credit limit exceeded (50000 KREDI limit)."],
      [250.5, "Credit limit exceeded (250.5 KREDI limit)."],
    ] as const) {
      const order = at("Submitted", { totalPrice: Kredi.of(limit + 0.0001) });
      order.apply(stockReserved, Kredi.of(limit));
      assert.equal(order.status, "Failed");
      assert.equal(order.failureReason, reason);
      assert.deepEqual(types(order), ["StatusChanged", "StatusChanged", ...compensation]);
    }
  });

  it("requests shipment once payment is processed", () => {
    const order = at("StockReserved");
    order.apply(paymentProcessed, LIMIT);
    assert.equal(order.status, "Shipping");
    assert.deepEqual(order.events, [
      { type: "StatusChanged", status: "Shipping", reason: null, trackingNumber: null },
      { type: "ShipmentRequested" },
    ]);
  });

  it("completes with the tracking number", () => {
    const order = at("Shipping");
    order.apply(dispatched, LIMIT);
    assert.equal(order.status, "Completed");
    assert.equal(order.trackingNumber, "TRK-1");
    assert.deepEqual(order.events, [
      { type: "StatusChanged", status: "Completed", reason: null, trackingNumber: "TRK-1" },
      { type: "OrderCompleted" },
    ]);
  });

  it("fails with the given reason and compensates once", () => {
    for (const [status, type] of [
      ["Submitted", "StockReservationFailedEvent"],
      ["StockReserved", "PaymentFailedEvent"],
      ["Shipping", "ShipmentFailedEvent"],
    ] as const) {
      const order = at(status);
      order.apply({ type, reason: "boom" }, LIMIT);
      assert.equal(order.status, "Failed");
      assert.equal(order.failureReason, "boom");
      assert.deepEqual(types(order), ["StatusChanged", ...compensation]);
    }
  });

  it("gives a payment failure without a reason a default one, and the others none", () => {
    const unpaid = at("StockReserved");
    unpaid.apply({ type: "PaymentFailedEvent", reason: null }, LIMIT);
    assert.equal(unpaid.failureReason, "Payment failed");
    const unshipped = at("Shipping");
    unshipped.apply({ type: "ShipmentFailedEvent", reason: null }, LIMIT);
    assert.equal(unshipped.failureReason, null);
  });

  it("compensates a late reservation or debit without reviving a failed order", () => {
    for (const [event, undo] of [[stockReserved, "StockReleaseRequested"], [paymentProcessed, "RefundRequested"]] as const) {
      const order = at("Failed");
      order.apply(event, LIMIT);
      assert.equal(order.status, "Failed");
      assert.equal(order.statusChanged, false);
      assert.deepEqual(types(order), [undo]);
    }
  });

  it("ignores stale, repeated and post-terminal events", () => {
    const late = "late";
    const ignored: [OrderStatus, SagaEvent][] = [
      ["Submitted", dispatched],
      ["StockReserved", stockReserved],
      ["Shipping", stockReserved],
      ["Completed", { type: "ShipmentFailedEvent", reason: late }],
      ["Completed", paymentProcessed],
      ["Failed", dispatched],
      ["Failed", { type: "StockReservationFailedEvent", reason: late }],
    ];
    for (const [status, event] of ignored) {
      const order = at(status);
      order.apply(event, LIMIT);
      assert.equal(order.status, status, `${status} + ${event.type}`);
      assert.equal(order.statusChanged, false);
      assert.deepEqual(order.events, []);
    }
  });
});

describe("Order.expire", () => {
  it("fails an active order with the timeout reason and compensates", () => {
    const order = at("Shipping");
    assert.equal(order.expire(), true);
    assert.equal(order.status, "Failed");
    assert.equal(order.failureReason, "Saga timed out in state Shipping");
    assert.deepEqual(types(order), ["StatusChanged", ...compensation]);
    // The timeout status event has never carried a trackingNumber field.
    assert.equal("trackingNumber" in order.events[0], false);
  });

  it("leaves a finished order alone", () => {
    for (const status of ["Completed", "Failed"] as const) {
      const order = at(status);
      assert.equal(order.expire(), false);
      assert.equal(order.status, status);
      assert.deepEqual(order.events, []);
    }
  });
});
