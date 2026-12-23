import assert from "node:assert/strict";
import { beforeEach, describe, it } from "node:test";
import { Kredi } from "../domain/amounts.js";
import type { SagaEvent } from "../domain/sagaTransitions.js";
import { InMemoryOrders } from "../testing/inMemoryOrders.js";
import { CREDIT_LIMIT, newCustomerId, newOrderId, orderFacts } from "../testing/orders.js";
import { OrderSaga } from "./orderSaga.js";

// What each use case does with the order it finds. That it does so under a lock and in one transaction is
// proven on PostgreSQL in saga.integration.test.ts.
describe("OrderSaga", () => {
  let orders: InMemoryOrders;
  let saga: OrderSaga;
  beforeEach(() => {
    orders = new InMemoryOrders();
    saga = new OrderSaga(orders, CREDIT_LIMIT);
  });

  const stockReserved: SagaEvent = { type: "StockReservedEvent" };
  const delivery = (messageId: string) => ({ messageId, eventType: stockReserved.type });

  it("applies an answer once, however often it is delivered", async () => {
    const order = orderFacts();
    orders.given(order, "Failed");
    await saga.applyEvent(order.id, stockReserved, delivery("a"));
    await saga.applyEvent(order.id, stockReserved, delivery("a"));
    assert.deepEqual(orders.eventsOf(order.id), ["StockReleaseRequested"]);
    await saga.applyEvent(order.id, stockReserved, delivery("b"));
    assert.deepEqual(orders.eventsOf(order.id), ["StockReleaseRequested", "StockReleaseRequested"]);
  });

  it("asks for no payment above the credit limit it was given", async () => {
    const order = orderFacts({ totalPrice: Kredi.of(250) });
    orders.given(order, "Submitted");
    await new OrderSaga(orders, Kredi.of(249.9999)).applyEvent(order.id, stockReserved, delivery("a"));
    assert.equal(orders.statusOf(order.id), "Failed");
  });

  it("ignores an answer about an order it does not have", async () => {
    await saga.applyEvent(newOrderId(), stockReserved, delivery("a"));
  });

  it("cancels only for the owner and reports how it went", async () => {
    const order = orderFacts();
    orders.given(order, "StockReserved");
    assert.deepEqual(await saga.cancel(order.id, newCustomerId()), { outcome: "not-found" });
    assert.deepEqual(await saga.cancel(newOrderId(), order.customerId), { outcome: "not-found" });
    assert.equal(orders.statusOf(order.id), "StockReserved");

    const cancelled = await saga.cancel(order.id, order.customerId);
    assert(cancelled.outcome === "cancelled");
    assert.equal(cancelled.order.status, "Failed");
    assert.equal((await saga.cancel(order.id, order.customerId)).outcome, "already-failed");
  });

  it("expires only a saga that is still overdue in the state it was found in", async () => {
    const order = orderFacts();
    orders.given(order, "Submitted");
    assert.equal(await saga.expire({ orderId: order.id, status: "Submitted" }), false);
    orders.overdue.add(order.id);
    assert.equal(await saga.expire({ orderId: order.id, status: "StockReserved" }), false);
    assert.equal(await saga.expire({ orderId: order.id, status: "Submitted" }), true);
    assert.equal(orders.statusOf(order.id), "Failed");
    assert.equal(await saga.expire({ orderId: newOrderId(), status: "Submitted" }), false);
  });

  it("stops a deleted account's open orders at once and erases its settled ones later, nobody else's", async () => {
    const customerId = newCustomerId();
    const [open, shipping, done] = [1, 2, 3].map(() => orderFacts({ customerId }));
    const [stranger, strangerDone] = [orderFacts(), orderFacts()];
    orders.given(open, "Submitted");
    orders.given(shipping, "Shipping");
    orders.given(done, "Completed");
    orders.given(stranger, "Shipping");
    orders.given(strangerDone, "Completed");
    assert.equal(await saga.eraseDeletedAccounts(), 0);

    assert.equal(await saga.closeAccount(customerId), 2);
    assert.equal(await saga.closeAccount(customerId), 0);
    assert.deepEqual([open, shipping, done].map(({ id }) => orders.statusOf(id)), ["Failed", "Failed", "Completed"]);

    assert.equal(await saga.eraseDeletedAccounts(), 1);
    assert.equal(orders.statusOf(done.id), undefined);
    assert.equal(orders.statusOf(open.id), "Failed", "its saga may still get an answer");
    assert.deepEqual([stranger, strangerDone].map(({ id }) => orders.statusOf(id)), ["Shipping", "Completed"]);
  });
});
