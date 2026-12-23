import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { describe, it } from "node:test";
import { Grams, Kredi } from "../domain/amounts.js";
import { Order, type OrderFacts } from "../domain/order.js";
import type { OrderStatus, SagaEvent } from "../domain/sagaTransitions.js";
import { CREDIT_LIMIT, newCustomerId, newOrderId, orderFacts } from "../testing/orders.js";
import { integrationEventsOf, type IntegrationEvent } from "./integrationEvents.js";
import { exchangeName, parseEnvelope, wrapEnvelope, type ConsumedEventType } from "./massTransit.js";

const facts = orderFacts({
  id: newOrderId(),
  customerId: newCustomerId(),
  quantity: Grams.of(2.5),
  totalPrice: Kredi.of(120.1234),
  compoundSlug: "auric-chloride",
  compoundFormula: "AuCl3",
  productLabel: "AuCl3 · AU",
});
const { id: orderId, customerId } = facts;

const after = (status: OrderStatus, decide: (order: Order) => void, overrides: Partial<OrderFacts> = {}) => {
  const order = Order.restore({ ...facts, ...overrides }, status, null);
  decide(order);
  return integrationEventsOf(order);
};
const applying = (event: SagaEvent) => (order: Order) => order.apply(event, CREDIT_LIMIT);

describe("the events other services receive", () => {
  const goods = { orderId, elementSymbol: "AU", quantity: 2.5 };
  const purchase = { ...goods, customerId };
  const compensation: IntegrationEvent[] = [
    { type: "OrderStockReleaseEvent", payload: goods },
    { type: "PaymentRefundRequestedEvent", payload: purchase },
  ];
  const status = (value: OrderStatus, errorMessage: string | null, tracking: object): IntegrationEvent => ({
    type: "UpdateOrderStatusEvent",
    payload: { orderId, customerId, status: value, errorMessage, ...tracking },
  });

  // Every payload in full: these JSON shapes are read by .NET, Java and webhook receivers.
  it("announce a new order", () => {
    assert.deepEqual(integrationEventsOf(Order.place(facts, CREDIT_LIMIT)), [
      status("Submitted", null, {}),
      { type: "OrderSubmittedEvent", payload: { ...purchase, totalPrice: 120.1234 } },
    ]);
  });

  it("ask the wallet for the total and the shipment for the grams", () => {
    assert.deepEqual(after("Submitted", applying({ type: "StockReservedEvent" })), [
      status("StockReserved", null, { trackingNumber: null }),
      { type: "PaymentRequestedEvent", payload: { ...purchase, amount: 120.1234 } },
    ]);
    assert.deepEqual(after("StockReserved", applying({ type: "PaymentProcessedEvent" })), [
      status("Shipping", null, { trackingNumber: null }),
      { type: "ShipmentRequestedEvent", payload: purchase },
    ]);
  });

  it("credit the assets and close the order when it is delivered", () => {
    const delivered = applying({ type: "ShipmentDispatchedEvent", trackingNumber: "TRK-1" });
    const asset = { ...purchase, totalPrice: 120.1234, compoundSlug: "auric-chloride", productLabel: "AuCl3 · AU" };
    assert.deepEqual(after("Shipping", delivered), [
      status("Completed", null, { trackingNumber: "TRK-1" }),
      { type: "AssetsCreditedEvent", payload: asset },
      { type: "OrderCompletedEvent", payload: goods },
    ]);
    const [, element] = after("Shipping", delivered, { compoundSlug: null, productLabel: "AU" });
    assert.deepEqual(element.payload, { ...asset, compoundSlug: "elemental", productLabel: "AU" });
  });

  it("give the reason of a failure and undo stock and payment", () => {
    assert.deepEqual(after("Submitted", (order) => order.cancel("customer")), [
      status("Failed", "Cancelled by customer", { trackingNumber: null }),
      ...compensation,
    ]);
    // The timeout status event has never carried a trackingNumber field.
    assert.deepEqual(after("Shipping", (order) => order.expire()), [
      status("Failed", "Saga timed out in state Shipping", {}),
      ...compensation,
    ]);
  });
});

describe("the shared contract (shared-lib/Events)", () => {
  /** "camelCase field" → whether the C# record has a default for it, for every `public record XEvent(...)`. */
  const declared = new Map<string, Map<string, boolean>>();
  for (const file of ["IntegrationEvents.cs", "ShipmentEvents.cs"]) {
    const source = readFileSync(new URL(`../../../shared-lib/Events/${file}`, import.meta.url), "utf8");
    for (const [, name, parameters] of source.matchAll(/public record (\w+)\(([^)]*)\)/g)) {
      const fields = parameters.split(",").map((parameter) => {
        const [declaration, fallback] = parameter.split("=");
        const field = declaration.trim().split(/\s+/).pop()!;
        return [field[0].toLowerCase() + field.slice(1), fallback !== undefined] as const;
      });
      declared.set(name, new Map(fields));
    }
  }

  it("declares every event and field this service publishes", () => {
    const published = [
      ...integrationEventsOf(Order.place(facts, CREDIT_LIMIT)),
      ...after("Submitted", applying({ type: "StockReservedEvent" })),
      ...after("StockReserved", applying({ type: "PaymentProcessedEvent" })),
      ...after("Shipping", applying({ type: "ShipmentDispatchedEvent", trackingNumber: "TRK-1" })),
      ...after("Shipping", (order) => order.expire()),
    ];
    assert.equal(new Set(published.map((event) => event.type)).size, 8);
    for (const { type, payload } of published) {
      const fields = declared.get(type);
      assert(fields, `${type} is not in shared-lib/Events`);
      for (const field of Object.keys(payload)) assert(fields.has(field), `${type}.${field} is not declared`);
      for (const [field, isOptional] of fields) assert(isOptional || field in payload, `${type}.${field} is missing`);
    }
  });

  it("declares every event and field this service reads", () => {
    const read: Record<ConsumedEventType, string[]> = {
      StockReservedEvent: ["orderId"],
      StockReservationFailedEvent: ["orderId", "reason"],
      PaymentProcessedEvent: ["orderId"],
      PaymentFailedEvent: ["orderId", "reason"],
      ShipmentDispatchedEvent: ["orderId", "trackingNumber"],
      ShipmentFailedEvent: ["orderId", "reason"],
      UserDeletedEvent: ["userId"],
    };
    for (const [type, fields] of Object.entries(read)) {
      for (const field of fields) assert(declared.get(type)?.has(field), `${type}.${field} is not declared`);
    }
  });

  it("names the exchange and the message URN the way MassTransit does", () => {
    assert.equal(exchangeName("OrderSubmittedEvent"), "Element.Shared.Events:OrderSubmittedEvent");
    const body = wrapEnvelope("OrderCompletedEvent", { orderId }, "the-outbox-id");
    assert.deepEqual(JSON.parse(body.toString()).messageType, ["urn:message:Element.Shared.Events:OrderCompletedEvent"]);
    assert.deepEqual(parseEnvelope(body), { messageId: "the-outbox-id", type: "OrderCompletedEvent", message: { orderId } });
  });
});
