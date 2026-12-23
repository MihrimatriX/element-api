import "../testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { OrderSaga } from "../application/orderSaga.js";
import type { OrderId } from "../domain/ids.js";
import { InMemoryOrders } from "../testing/inMemoryOrders.js";
import { CREDIT_LIMIT, orderFacts } from "../testing/orders.js";
import { sweepOverdueSagas, TimeoutSweeper } from "./timeoutSweeper.js";

/** A store with three overdue orders whose first one fails with `error` when it is locked. */
function overdueOrders(error?: Error) {
  const locked: OrderId[] = [];
  class Orders extends InMemoryOrders {
    override async lock(orderId: OrderId) {
      locked.push(orderId);
      if (error && locked.length === 1) throw error;
      return super.lock(orderId);
    }
  }
  const orders = new Orders();
  for (const facts of [orderFacts(), orderFacts(), orderFacts()]) {
    orders.given(facts, "Submitted");
    orders.overdue.add(facts.id);
  }
  return { orders, locked, saga: new OrderSaga(orders, CREDIT_LIMIT) };
}

describe("sweepOverdueSagas", () => {
  it("goes on with the other orders when one fails", async () => {
    const { saga, locked } = overdueOrders(new Error("broken row"));
    assert.equal(await sweepOverdueSagas(saga), 2);
    assert.equal(locked.length, 3);
  });

  it("ends when the database goes away, instead of trying and reporting every order", async () => {
    const { saga, locked } = overdueOrders(Object.assign(new Error("gone"), { code: "57P01" }));
    await assert.rejects(sweepOverdueSagas(saga), /gone/);
    assert.equal(locked.length, 1);
  });
});

describe("TimeoutSweeper", () => {
  const SWEEP_MS = 5_000;
  const setUp = () => {
    const { orders, saga } = overdueOrders();
    const clock = { now: 1_000_000 };
    const sweeper = new TimeoutSweeper(saga, SWEEP_MS, () => clock.now);
    const failed = () => [...orders.overdue].filter((id) => orders.statusOf(id) === "Failed").length;
    return { orders, clock, sweeper, failed };
  };

  it("fails overdue orders at its normal pace, the first time included", async () => {
    const { clock, sweeper, failed } = setUp();
    clock.now += SWEEP_MS;
    await sweeper.run();
    assert.equal(failed(), 3);
  });

  it("gives every waiting order its full time again after a gap in which no answer could arrive", async () => {
    const { orders, clock, sweeper } = setUp();
    const waiting = [...orders.overdue];
    clock.now += 170_000;
    await sweeper.run();
    assert.deepEqual(waiting.map((id) => orders.statusOf(id)), ["Submitted", "Submitted", "Submitted"]);

    // From then on time counts again.
    orders.overdue.add(waiting[0]);
    clock.now += SWEEP_MS;
    await sweeper.run();
    assert.equal(orders.statusOf(waiting[0]), "Failed");
  });

  it("still knows about the gap when the database is not back at the first try", async () => {
    const { orders, clock, sweeper } = setUp();
    const waiting = [...orders.overdue];
    const restart = orders.restartDeadlines.bind(orders);
    orders.restartDeadlines = () => Promise.reject(new Error("still away"));
    clock.now += 170_000;
    await assert.rejects(sweeper.run(), /still away/);
    orders.restartDeadlines = restart;
    await sweeper.run();
    assert.deepEqual(waiting.map((id) => orders.statusOf(id)), ["Submitted", "Submitted", "Submitted"]);
  });
});
