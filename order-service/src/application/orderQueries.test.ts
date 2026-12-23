import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { Kredi } from "../domain/amounts.js";
import { InMemoryOrders } from "../testing/inMemoryOrders.js";
import { newCustomerId, orderFacts } from "../testing/orders.js";
import { OrderQueries } from "./orderQueries.js";

describe("OrderQueries", () => {
  it("shows an order to its owner only", async () => {
    const orders = new InMemoryOrders();
    const queries = new OrderQueries(orders);
    const order = orderFacts();
    orders.given(order, "Submitted");
    assert.equal((await queries.find(order.id, order.customerId))?.facts.id, order.id);
    assert.equal(await queries.find(order.id, newCustomerId()), null);
  });

  it("counts every order but not the money of the failed ones", async () => {
    const orders = new InMemoryOrders();
    const customerId = newCustomerId();
    const statuses = ["Submitted", "Completed", "Completed", "Failed"] as const;
    for (const status of statuses) {
      orders.given(orderFacts({ customerId, totalPrice: Kredi.of(0.1) }), status);
    }
    const stats = await new OrderQueries(orders).stats(customerId);
    assert.deepEqual(stats, {
      total: 4,
      totalSpent: Kredi.of(0.3),
      byStatus: { Submitted: 1, Completed: 2, Failed: 1 },
    });
  });
});
