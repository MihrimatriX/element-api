import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  sagaCanTimeOut,
  sagaCustomerCanCancel,
  sagaReaction,
  type OrderStatus,
  type SagaEventType,
} from "./sagaTransitions.js";

const STATUSES: OrderStatus[] = ["Submitted", "StockReserved", "Shipping", "Completed", "Failed"];

describe("sagaReaction", () => {
  // Written out in full on purpose: 30 pairs are the whole behaviour of the saga.
  const expected: Record<SagaEventType, string[]> = {
    //                            Submitted          StockReserved       Shipping    Completed  Failed
    StockReservedEvent: ["request-payment", "ignore", "ignore", "ignore", "release-stock"],
    StockReservationFailedEvent: ["fail", "ignore", "ignore", "ignore", "ignore"],
    PaymentProcessedEvent: ["ignore", "request-shipment", "ignore", "ignore", "refund-payment"],
    PaymentFailedEvent: ["ignore", "fail", "ignore", "ignore", "ignore"],
    ShipmentDispatchedEvent: ["ignore", "ignore", "complete", "ignore", "ignore"],
    ShipmentFailedEvent: ["ignore", "ignore", "fail", "ignore", "ignore"],
  };

  it("moves an order only along the purchase, and undoes what reaches a failed one late", () => {
    for (const [event, reactions] of Object.entries(expected)) {
      const actual = STATUSES.map((status) => sagaReaction(status, event as SagaEventType));
      assert.deepEqual(actual, reactions, event);
    }
  });

  it("never moves an order whose status this version does not know", () => {
    assert.equal(sagaReaction("Archived" as OrderStatus, "StockReservedEvent"), "ignore");
    assert.equal(sagaCanTimeOut("Archived" as OrderStatus), false);
    assert.equal(sagaCustomerCanCancel("Archived" as OrderStatus), false);
  });
});

describe("sagaCanTimeOut", () => {
  it("times out only states that wait for another service", () => {
    assert.deepEqual(STATUSES.filter(sagaCanTimeOut), ["Submitted", "StockReserved", "Shipping"]);
  });
});

describe("sagaCustomerCanCancel", () => {
  it("lets the customer cancel until the order is handed to shipping", () => {
    assert.deepEqual(STATUSES.filter(sagaCustomerCanCancel), ["Submitted", "StockReserved"]);
  });
});
