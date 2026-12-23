// The transaction guarantees of the purchase saga on a real PostgreSQL: what commits together, what a row
// lock decides when two parties want the same order, and what stays when something fails half way.
import "./testing/quiet.js";
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { after, before, describe, it } from "node:test";
import { setTimeout } from "node:timers/promises";
import { OrderSaga } from "./application/orderSaga.js";
import { PgOrderStore } from "./db/orderStore.js";
import { createPool } from "./db/pool.js";
import { initDb } from "./db/schema.js";
import type { OrderId } from "./domain/ids.js";
import { Order, type OrderFacts } from "./domain/order.js";
import { createSagaMessageHandler } from "./saga/messageTranslator.js";
import { sweepOverdueSagas } from "./saga/timeoutSweeper.js";
import { CREDIT_LIMIT, newCustomerId, newOrderId, orderFacts } from "./testing/orders.js";
import { SAGA_TIMEOUTS, startTestDatabase, waitForLockWaiters } from "./testing/postgres.js";

const database = await startTestDatabase();

describe("purchase saga on PostgreSQL", { skip: !database && "needs Docker or DATABASE_URL" }, () => {
  if (!database) return;
  const pool = createPool(database.url);
  const store = new PgOrderStore(pool, SAGA_TIMEOUTS);
  const saga = new OrderSaga(store, CREDIT_LIMIT);
  const handle = createSagaMessageHandler(saga);

  before(() => initDb(pool));
  after(async () => {
    await pool.end();
    await database.close();
  });

  const place = async (overrides: Partial<OrderFacts> = {}) => {
    const facts = orderFacts(overrides);
    await store.inTransaction((unit) => unit.add(Order.place(facts, CREDIT_LIMIT)));
    return facts;
  };
  /** A message as the other services send it; the details only matter to the events that carry them. */
  const message = (type: string, orderId: string, messageId = randomUUID()) =>
    Buffer.from(
      JSON.stringify({
        messageId,
        messageType: [`urn:message:Element.Shared.Events:${type}`],
        message: { orderId, trackingNumber: "TRK-TEST", reason: "test failure" },
      }),
    );
  const receive = async (orderId: string, ...types: string[]) => {
    for (const type of types) await handle(message(type, orderId));
  };
  const statusOf = async (orderId: OrderId) => (await store.find(orderId))?.status;
  const sagaOf = async (orderId: string) =>
    (await pool.query("SELECT current_state, error_message, deadline_at FROM saga_state WHERE order_id = $1", [orderId])).rows[0];
  const countOutbox = async (type: string, orderId: string) =>
    (
      await pool.query("SELECT 1 FROM outbox_messages WHERE message_type = $1 AND payload->>'orderId' = $2", [type, orderId])
    ).rowCount;
  const makeOverdue = (orderId: string) =>
    pool.query("UPDATE saga_state SET deadline_at = NOW() - INTERVAL '1 second' WHERE order_id = $1", [orderId]);

  /** Lets both parties queue for the order's row lock, `first` ahead of `second`, and then opens it. */
  const race = async <A, B>(orderId: string, first: () => Promise<A>, second: () => Promise<B>): Promise<[A, B]> => {
    const blocker = await pool.connect();
    try {
      await blocker.query("BEGIN");
      await blocker.query("SELECT 1 FROM orders WHERE id = $1 FOR UPDATE", [orderId]);
      const firstResult = first();
      await waitForLockWaiters(pool, 1);
      const secondResult = second();
      await waitForLockWaiters(pool, 2);
      await blocker.query("COMMIT");
      return await Promise.all([firstResult, secondResult]);
    } finally {
      blocker.release();
    }
  };

  describe("one purchase", () => {
    it("goes from Submitted to Completed, asking each service once", async () => {
      const { id } = await place({ compoundSlug: "nacl", productLabel: "NaCl" });
      const steps: [string | null, string, string][] = [
        [null, "Submitted", "OrderSubmittedEvent"],
        ["StockReservedEvent", "StockReserved", "PaymentRequestedEvent"],
        ["PaymentProcessedEvent", "Shipping", "ShipmentRequestedEvent"],
        ["ShipmentDispatchedEvent", "Completed", "AssetsCreditedEvent"],
      ];
      for (const [answer, status, request] of steps) {
        if (answer) await receive(id, answer);
        assert.equal(await statusOf(id), status);
        assert.equal((await sagaOf(id)).current_state, status);
        assert.equal(await countOutbox(request, id), 1);
      }
      assert.equal((await store.find(id))?.trackingNumber, "TRK-TEST");
      assert.equal((await sagaOf(id)).deadline_at, null);
      // The late failure of a delivered shipment changes nothing.
      await receive(id, "ShipmentFailedEvent");
      assert.equal(await statusOf(id), "Completed");
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 0);
    });

    it("compensates once when the shipment fails, and a late delivery cannot revive it", async () => {
      const { id } = await place();
      await receive(id, "StockReservedEvent", "PaymentProcessedEvent", "ShipmentFailedEvent", "ShipmentDispatchedEvent");
      assert.equal(await statusOf(id), "Failed");
      assert.equal((await sagaOf(id)).error_message, "test failure");
      assert.equal(await countOutbox("OrderStockReleaseEvent", id), 1);
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
      assert.equal(await countOutbox("AssetsCreditedEvent", id), 0);
    });

    it("is applied once when the broker delivers the same message twice at once", async () => {
      const { id } = await place();
      const reserved = message("StockReservedEvent", id);
      await race(id, () => handle(reserved), () => handle(reserved));
      await receive(id, "PaymentProcessedEvent");
      const failed = message("ShipmentFailedEvent", id);
      await race(id, () => handle(failed), () => handle(failed));
      assert.equal(await countOutbox("PaymentRequestedEvent", id), 1);
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
      const marks = await pool.query("SELECT 1 FROM processed_messages WHERE order_id = $1", [id]);
      assert.equal(marks.rowCount, 3);
    });

    it("knows a repeated message by its id, also where the state would let it act again", async () => {
      // Every late reservation of a failed order is released, so only the id tells a repeat from a new one.
      const { id } = await place();
      await receive(id, "StockReservationFailedEvent");
      const late = message("StockReservedEvent", id);
      await handle(late);
      await handle(late);
      assert.equal(await countOutbox("OrderStockReleaseEvent", id), 2, "one for the failure, one for the late reservation");
      await receive(id, "StockReservedEvent");
      assert.equal(await countOutbox("OrderStockReleaseEvent", id), 3, "another message is another reservation");
    });

    it("is placed once per id", async () => {
      const facts = await place();
      const again = await store.inTransaction((unit) => unit.add(Order.place(facts, CREDIT_LIMIT)));
      assert.equal(again, false);
      assert.equal(await countOutbox("OrderSubmittedEvent", facts.id), 1);
    });

    it("fails an order from before the credit limit, and the outbox keeps the order of the decisions", async () => {
      const { id } = await place();
      await pool.query("UPDATE orders SET total_price = 60000 WHERE id = $1", [id]);
      await receive(id, "StockReservedEvent");
      assert.equal((await sagaOf(id)).error_message, "Credit limit exceeded (50000 KREDI limit).");
      assert.equal(await countOutbox("PaymentRequestedEvent", id), 0);
      const statuses = await pool.query(
        `SELECT payload->>'status' AS status, payload->>'customerId' AS owner FROM outbox_messages
          WHERE message_type = 'UpdateOrderStatusEvent' AND payload->>'orderId' = $1 ORDER BY created_at`,
        [id],
      );
      assert.deepEqual(statuses.rows.map((row) => row.status), ["Submitted", "StockReserved", "Failed"]);
      assert.ok(statuses.rows.every((row) => row.owner), "a status event always names its owner");
    });
  });

  describe("a transaction", () => {
    it("takes state and inbox back with a failed outbox write, so the redelivery succeeds", async () => {
      const { id } = await place();
      await receive(id, "StockReservedEvent");
      await pool.query(`
        CREATE FUNCTION refuse_shipment_request() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NEW.message_type = 'ShipmentRequestedEvent' THEN RAISE EXCEPTION 'outbox down'; END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER refuse_shipment_request BEFORE INSERT ON outbox_messages
          FOR EACH ROW EXECUTE FUNCTION refuse_shipment_request();`);
      const paid = message("PaymentProcessedEvent", id);
      try {
        await assert.rejects(handle(paid), /outbox down/);
      } finally {
        await pool.query("DROP TRIGGER refuse_shipment_request ON outbox_messages");
      }
      assert.equal(await statusOf(id), "StockReserved");
      assert.equal(await countOutbox("UpdateOrderStatusEvent", id), 2);

      await handle(paid);
      assert.equal(await statusOf(id), "Shipping");
      assert.equal(await countOutbox("ShipmentRequestedEvent", id), 1);
    });

    it("cannot store what the rules forbid", async () => {
      const { id } = await place();
      const forbidden: [string, RegExp][] = [
        ["UPDATE orders SET status = 'Lost' WHERE id = $1", /orders_valid/],
        ["UPDATE orders SET quantity = 0 WHERE id = $1", /orders_valid/],
        ["UPDATE orders SET total_price = 0 WHERE id = $1", /orders_valid/],
        ["UPDATE saga_state SET current_state = 'Lost' WHERE order_id = $1", /saga_state_valid/],
        ["UPDATE saga_state SET order_id = gen_random_uuid() WHERE order_id = $1", /saga_state_order/],
      ];
      for (const [sql, constraint] of forbidden) {
        await assert.rejects(pool.query(sql, [id]), constraint);
      }
    });

    it("upgrades a database whose old rows break today's constraints", async () => {
      const [orphan, orderId] = [randomUUID(), randomUUID()];
      await pool.query(`
        ALTER TABLE saga_state DROP CONSTRAINT saga_state_order, DROP CONSTRAINT saga_state_valid;
        ALTER TABLE orders DROP CONSTRAINT orders_valid;`);
      await pool.query(
        `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status) VALUES ($1, $1, 'AU', 1, 1, 'Archived')`,
        [orderId],
      );
      await pool.query(
        `INSERT INTO saga_state (order_id, customer_id, element_symbol, quantity, total_price, current_state, deadline_at)
         VALUES ($1, $1, 'AU', 1, 1, 'Archived', NOW())`,
        [orphan],
      );
      await initDb(pool);
      await initDb(pool);
      const constraints = await pool.query(
        "SELECT conname FROM pg_constraint WHERE conrelid IN ('orders'::regclass, 'saga_state'::regclass) AND NOT convalidated ORDER BY 1",
      );
      assert.deepEqual(constraints.rows.map((row) => row.conname), ["orders_valid", "saga_state_order", "saga_state_valid"]);
      // An order whose status this version does not know is still shown, and nothing moves it.
      await receive(orderId, "StockReservedEvent");
      assert.equal(await statusOf(orderId as OrderId), "Archived");
      // Writing to such a row breaks its constraint, so the sweeper has to pass it over.
      await saga.restartDeadlines();
      await sweepOverdueSagas(saga);
    });
  });

  describe("a cancellation", () => {
    it("fails the order with the customer's reason, once, and only for its owner", async () => {
      const { id, customerId } = await place();
      await receive(id, "StockReservedEvent");
      assert.equal((await saga.cancel(id, newCustomerId())).outcome, "not-found");
      assert.equal(await statusOf(id), "StockReserved");

      assert.equal((await saga.cancel(id, customerId)).outcome, "cancelled");
      assert.equal((await saga.cancel(id, customerId)).outcome, "already-failed");
      assert.equal(await statusOf(id), "Failed");
      assert.equal((await sagaOf(id)).error_message, "Cancelled by customer");
      assert.equal(await countOutbox("OrderStockReleaseEvent", id), 1);
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
    });

    it("wins against a payment reply that comes second: the debit is refunded and nothing ships", async () => {
      const { id, customerId } = await place();
      await receive(id, "StockReservedEvent");
      const paid = message("PaymentProcessedEvent", id);
      const [cancelled] = await race(id, () => saga.cancel(id, customerId), () => handle(paid));
      assert.equal(cancelled.outcome, "cancelled");
      assert.equal(await statusOf(id), "Failed");
      // Its own refund request, and one more for the debit that came after.
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 2);
      assert.equal(await countOutbox("ShipmentRequestedEvent", id), 0);
    });

    it("loses against a payment reply that comes first: the order ships and nothing is refunded", async () => {
      const { id, customerId } = await place();
      await receive(id, "StockReservedEvent");
      const paid = message("PaymentProcessedEvent", id);
      const [, late] = await race(id, () => handle(paid), () => saga.cancel(id, customerId));
      assert.equal(late.outcome, "too-late");
      assert.equal(await statusOf(id), "Shipping");
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 0);
      assert.equal(await countOutbox("ShipmentRequestedEvent", id), 1);
    });

    it("releases a reservation whichever of the two comes first", async () => {
      for (const cancelFirst of [true, false]) {
        const { id, customerId } = await place();
        const cancel = () => saga.cancel(id, customerId);
        const reserve = () => handle(message("StockReservedEvent", id));
        await (cancelFirst ? race(id, cancel, reserve) : race(id, reserve, cancel));
        assert.equal(await statusOf(id), "Failed");
        assert.equal(await countOutbox("OrderStockReleaseEvent", id), cancelFirst ? 2 : 1);
        assert.equal(await countOutbox("PaymentRequestedEvent", id), cancelFirst ? 0 : 1);
        assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
      }
    });
  });

  describe("a timeout", () => {
    it("fails an overdue order once, whatever it waits for", async () => {
      const waits = { Submitted: [], StockReserved: ["StockReservedEvent"], Shipping: ["StockReservedEvent", "PaymentProcessedEvent"] };
      for (const [status, answers] of Object.entries(waits)) {
        const { id } = await place();
        await receive(id, ...answers);
        assert.equal(await sweepOverdueSagas(saga), 0, "a saga within its deadline is left alone");
        await makeOverdue(id);
        assert.equal(await sweepOverdueSagas(saga), 1, status);
        assert.equal(await sweepOverdueSagas(saga), 0, status);
        assert.equal(await statusOf(id), "Failed");
        assert.equal((await sagaOf(id)).error_message, `Saga timed out in state ${status}`);
        assert.equal(await countOutbox("OrderStockReleaseEvent", id), 1);
      }
    });

    it("does not lose a debit that comes after it: the refund is asked for again", async () => {
      const { id } = await place();
      await receive(id, "StockReservedEvent");
      await makeOverdue(id);
      await sweepOverdueSagas(saga);
      await receive(id, "PaymentProcessedEvent");
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 2);
      assert.equal(await statusOf(id), "Failed");
    });

    it("gives way to an answer that came just before it, whose state has a deadline of its own", async () => {
      const { id } = await place();
      await receive(id, "StockReservedEvent");
      await makeOverdue(id);
      const paid = message("PaymentProcessedEvent", id);
      const [, expired] = await race(id, () => handle(paid), () => saga.expire({ orderId: id, status: "StockReserved" }));
      assert.equal(expired, false);
      assert.equal(await statusOf(id), "Shipping");
      assert.ok((await sagaOf(id)).deadline_at > new Date());
    });

    it("happens once when two instances sweep at the same moment", async () => {
      const { id } = await place();
      await makeOverdue(id);
      const expire = () => saga.expire({ orderId: id, status: "Submitted" });
      assert.deepEqual(await race(id, expire, expire), [true, false]);
      assert.equal(await countOutbox("OrderStockReleaseEvent", id), 1);
      assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
    });

    it("counts from now again after a time in which no answer could arrive, with the limit of each state", async () => {
      const [submitted, shipping, finished] = [await place(), await place(), await place()];
      await receive(shipping.id, "StockReservedEvent", "PaymentProcessedEvent");
      await receive(finished.id, "StockReservationFailedEvent");
      await makeOverdue(submitted.id);
      await makeOverdue(shipping.id);
      await pool.query("DELETE FROM orders WHERE id <> ALL($1)", [[submitted.id, shipping.id, finished.id]]);

      assert.equal(await saga.restartDeadlines(), 2);
      assert.equal(await sweepOverdueSagas(saga), 0);
      const secondsLeft = async (id: string) =>
        Math.round(((await sagaOf(id)).deadline_at.getTime() - Date.now()) / 10_000) * 10;
      assert.equal(await secondsLeft(submitted.id), SAGA_TIMEOUTS.Submitted);
      assert.equal(await secondsLeft(shipping.id), SAGA_TIMEOUTS.Shipping);
      assert.equal((await sagaOf(finished.id)).deadline_at, null);

      const withoutLimit = new PgOrderStore(pool, { Submitted: 0, StockReserved: 0, Shipping: 0 });
      assert.equal(await withoutLimit.restartDeadlines(), 2);
      assert.equal((await sagaOf(submitted.id)).deadline_at, null);
    });

    it("is switched off for a state whose limit is 0", async () => {
      const patient = new PgOrderStore(pool, { ...SAGA_TIMEOUTS, Submitted: 0 });
      const facts = orderFacts();
      await patient.inTransaction((unit) => unit.add(Order.place(facts, CREDIT_LIMIT)));
      assert.equal((await sagaOf(facts.id)).deadline_at, null);
    });
  });

  describe("a deleted account", () => {
    const announceDeletion = (userId: string) =>
      handle(
        Buffer.from(
          JSON.stringify({
            messageId: randomUUID(),
            messageType: ["urn:message:Element.Shared.Events:UserDeletedEvent"],
            message: { userId, deletedAt: new Date().toISOString() },
          }),
        ),
      );
    /** Moves the last change of the orders 11 minutes back. */
    const settle = (...orders: OrderFacts[]) =>
      pool.query("UPDATE saga_state SET updated_at = NOW() - INTERVAL '11 minutes' WHERE order_id = ANY($1::uuid[])", [
        orders.map((order) => order.id),
      ]);
    /** Moves the announcement 11 minutes back. */
    const ageAnnouncement = (customerId: string) =>
      pool.query("UPDATE deleted_customers SET announced_at = NOW() - INTERVAL '11 minutes' WHERE customer_id = $1", [customerId]);
    const publishEvents = (...orders: OrderFacts[]) =>
      pool.query("UPDATE outbox_messages SET published_at = NOW() WHERE payload->>'orderId' = ANY($1::text[])", [
        orders.map((order) => order.id),
      ]);
    const isNoted = async (customerId: string) =>
      Boolean((await pool.query("SELECT 1 FROM deleted_customers WHERE customer_id = $1", [customerId])).rowCount);
    const tracesOf = async (orderId: string) =>
      (
        await pool.query(
          `SELECT (SELECT count(*) FROM orders WHERE id = $1)::int AS orders,
                  (SELECT count(*) FROM saga_state WHERE order_id = $1)::int AS sagas,
                  (SELECT count(*) FROM processed_messages WHERE order_id = $1)::int AS marks,
                  (SELECT count(*) FROM outbox_messages WHERE payload->>'orderId' = $1::text)::int AS events`,
          [orderId],
        )
      ).rows[0];
    const NO_TRACE = { orders: 0, sagas: 0, marks: 0, events: 0 };
    const DELIVERED = ["StockReservedEvent", "PaymentProcessedEvent", "ShipmentDispatchedEvent"];

    it("has its open orders stopped at once, and late answers still find them", async () => {
      const customerId = newCustomerId();
      const [submitted, shipping] = [await place({ customerId }), await place({ customerId })];
      const stranger = await place();
      await receive(shipping.id, "StockReservedEvent", "PaymentProcessedEvent");

      await announceDeletion(customerId.toUpperCase());
      for (const { id } of [submitted, shipping]) {
        assert.equal(await statusOf(id), "Failed");
        assert.equal((await sagaOf(id)).error_message, "Account deleted");
        assert.equal(await countOutbox("OrderStockReleaseEvent", id), 1);
        assert.equal(await countOutbox("PaymentRefundRequestedEvent", id), 1);
      }
      assert.equal(await statusOf(stranger.id), "Submitted");

      // A late reservation is released, a late delivery credits nothing.
      await saga.eraseDeletedAccounts();
      await receive(submitted.id, "StockReservedEvent");
      assert.equal(await countOutbox("OrderStockReleaseEvent", submitted.id), 2);
      await receive(shipping.id, "ShipmentDispatchedEvent");
      assert.equal(await statusOf(shipping.id), "Failed");
      assert.equal(await countOutbox("AssetsCreditedEvent", shipping.id), 0);
    });

    it("is erased for good, however its orders ended and however close together it was announced", async () => {
      const customerId = newCustomerId();
      const [stopped, failed, delivered] = [await place({ customerId }), await place({ customerId }), await place({ customerId })];
      const stranger = await place();
      await receive(failed.id, "StockReservationFailedEvent");
      await receive(delivered.id, ...DELIVERED);
      await receive(stranger.id, ...DELIVERED);
      // The service was down for longer than the gap between the two announcements: they come back to back.
      await announceDeletion(customerId);
      await announceDeletion(customerId);
      // Slipped in on a cached API key just after the deletion, and went through.
      const afterwards = await place({ customerId });
      await receive(afterwards.id, ...DELIVERED);
      const mine = [stopped, failed, delivered, afterwards];

      await settle(...mine, stranger);
      await publishEvents(...mine, stranger);
      await ageAnnouncement(customerId);
      assert.equal(await saga.eraseDeletedAccounts(), 4);
      for (const { id } of mine) assert.deepEqual(await tracesOf(id), NO_TRACE);
      assert.equal(await isNoted(customerId), false, "the note goes with the last order");
      assert.equal(await statusOf(stranger.id), "Completed");
      assert.equal(await saga.eraseDeletedAccounts(), 0);
    });

    it("keeps an order until 10 minutes after its end, after the announcement and until its events are sent", async () => {
      const customerId = newCustomerId();
      const order = await place({ customerId });
      await receive(order.id, "StockReservationFailedEvent");
      await announceDeletion(customerId);
      const staysWhile = async (why: string) => {
        await saga.eraseDeletedAccounts();
        assert.equal(await statusOf(order.id), "Failed", why);
        assert.equal(await isNoted(customerId), true, why);
      };

      // After an outage the late answer to an old order can be in the queue right behind the announcement.
      await settle(order);
      await publishEvents(order);
      await staysWhile("the announcement has only just arrived");
      await ageAnnouncement(customerId);
      await pool.query("UPDATE saga_state SET updated_at = NOW() - INTERVAL '9 minutes' WHERE order_id = $1", [order.id]);
      await staysWhile("the order ended less than 10 minutes ago");
      await settle(order);
      await pool.query("UPDATE outbox_messages SET published_at = NULL WHERE payload->>'orderId' = $1", [order.id]);
      await staysWhile("its events are not sent yet");
      await publishEvents(order);
      await saga.eraseDeletedAccounts();
      assert.deepEqual(await tracesOf(order.id), NO_TRACE);
    });

    it("stays noted without any order for 10 minutes, and as long as an order is under way", async () => {
      const customerId = newCustomerId();
      await announceDeletion(customerId);
      await saga.eraseDeletedAccounts();
      assert.equal(await isNoted(customerId), true, "an order may still slip in on a cached API key");
      await ageAnnouncement(customerId);
      const order = await place({ customerId });
      await settle(order);
      await publishEvents(order);
      assert.equal(await saga.eraseDeletedAccounts(), 0);
      assert.equal(await statusOf(order.id), "Submitted");
      assert.equal(await isNoted(customerId), true);
    });

    it("loses an order whose status this version does not know", async () => {
      const [orderId, customerId] = [newOrderId(), newCustomerId()];
      await pool.query("ALTER TABLE orders DROP CONSTRAINT orders_valid");
      await pool.query(
        `INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status) VALUES ($1, $2, 'AU', 1, 1, 'Archived')`,
        [orderId, customerId],
      );
      await initDb(pool);
      await announceDeletion(customerId);
      await ageAnnouncement(customerId);
      await saga.eraseDeletedAccounts();
      assert.equal(await statusOf(orderId), undefined);
    });

    it("is erased once when two instances work at the same moment, without waiting for a busy order", async () => {
      const customerId = newCustomerId();
      const [busy, ...idle] = [await place({ customerId }), await place({ customerId }), await place({ customerId })];
      await announceDeletion(customerId);
      await settle(busy, ...idle);
      await publishEvents(busy, ...idle);
      await ageAnnouncement(customerId);
      const other = await pool.connect();
      try {
        await other.query("BEGIN");
        await other.query("SELECT 1 FROM orders WHERE id = $1 FOR UPDATE", [busy.id]);
        const sweeps = Promise.all([saga.eraseDeletedAccounts(), saga.eraseDeletedAccounts()]);
        const erased = await Promise.race([sweeps, setTimeout(5000, null, { ref: false })]);
        assert(erased, "a sweep waits for the busy order");
        assert.equal(erased[0] + erased[1], 2);
        await other.query("COMMIT");
      } finally {
        other.release(true);
      }
      assert.equal(await saga.eraseDeletedAccounts(), 1);
      assert.equal(await isNoted(customerId), false);
    });
  });

  it("ignores an answer about an order that is gone", async () => {
    await receive(newOrderId(), "StockReservedEvent");
  });
});
