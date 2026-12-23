import "../testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type { OrderSaga } from "../application/orderSaga.js";
import type { Delivery } from "../application/ports.js";
import type { SagaEvent } from "../domain/sagaTransitions.js";
import { UnusableMessageError } from "../messaging/sagaConsumer.js";
import { createSagaMessageHandler } from "./messageTranslator.js";

const ORDER = "0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10";
const MESSAGE = "7a1d6f1c-8f0e-4a39-b0a5-0d6a1c7f2e11";

/** Hands one message to the adapter and returns what it asked the use cases for. */
async function receive(type: string | undefined, message: unknown, messageId: string | undefined = MESSAGE) {
  const applied: { orderId: string; event: SagaEvent; delivery: Delivery }[] = [];
  const closed: string[] = [];
  const saga = {
    applyEvent: async (orderId: string, event: SagaEvent, delivery: Delivery) => {
      applied.push({ orderId, event, delivery });
    },
    closeAccount: async (customerId: string) => {
      closed.push(customerId);
      return 0;
    },
  } as unknown as OrderSaga;
  const messageType = type && [`urn:message:Element.Shared.Events:${type}`];
  await createSagaMessageHandler(saga)(Buffer.from(JSON.stringify({ messageId, messageType, message })));
  return { applied, closed };
}

describe("a saga message", () => {
  it("becomes an event of the order context, whichever casing the publisher uses", async () => {
    // MassTransit and the Java services write camelCase; a hand-made message may not.
    const cases: [string, object, SagaEvent][] = [
      ["StockReservedEvent", { orderId: ORDER }, { type: "StockReservedEvent" }],
      ["PaymentProcessedEvent", { OrderId: ORDER }, { type: "PaymentProcessedEvent" }],
      ["PaymentFailedEvent", { orderId: ORDER, reason: "broke" }, { type: "PaymentFailedEvent", reason: "broke" }],
      ["StockReservationFailedEvent", { OrderId: ORDER, Reason: "empty" }, { type: "StockReservationFailedEvent", reason: "empty" }],
      ["ShipmentFailedEvent", { orderId: ORDER }, { type: "ShipmentFailedEvent", reason: null }],
      ["ShipmentDispatchedEvent", { orderId: ORDER, trackingNumber: "TRK-1" }, { type: "ShipmentDispatchedEvent", trackingNumber: "TRK-1" }],
      ["ShipmentDispatchedEvent", { orderId: ORDER, trackingNumber: "" }, { type: "ShipmentDispatchedEvent", trackingNumber: null }],
    ];
    for (const [type, message, event] of cases) {
      const { applied } = await receive(type, message);
      assert.deepEqual(applied, [{ orderId: ORDER, event, delivery: { messageId: MESSAGE, eventType: type } }]);
    }
  });

  it("without a message id gets the same one on every delivery, and another one per order and type", async () => {
    const idOf = async (type: string, orderId: string) =>
      (await receive(type, { orderId }, "not-an-id")).applied[0].delivery.messageId;
    const first = await idOf("StockReservedEvent", ORDER);
    assert.equal(await idOf("StockReservedEvent", ORDER), first);
    assert.notEqual(await idOf("PaymentProcessedEvent", ORDER), first);
    assert.notEqual(await idOf("StockReservedEvent", MESSAGE), first);
  });

  it("of a type the saga does not use is ignored", async () => {
    for (const type of ["OrderSubmittedEvent", undefined]) {
      assert.deepEqual(await receive(type, { orderId: ORDER }), { applied: [], closed: [] });
    }
  });

  it("that cannot be read is refused instead of dropped", async () => {
    const handle = createSagaMessageHandler({} as OrderSaga);
    await assert.rejects(handle(Buffer.from("not json")), UnusableMessageError);
    await assert.rejects(receive("StockReservedEvent", { orderId: "42" }), UnusableMessageError);
    await assert.rejects(receive("PaymentProcessedEvent", null), UnusableMessageError);
    await assert.rejects(receive("UserDeletedEvent", { deletedAt: "2026-11-30T10:00:00Z" }), UnusableMessageError);
  });
});

describe("an account deletion", () => {
  it("closes the account under the lower-case id its orders are stored with", async () => {
    for (const message of [{ userId: ORDER }, { UserId: ORDER.toUpperCase() }]) {
      assert.deepEqual(await receive("UserDeletedEvent", message), { applied: [], closed: [ORDER] });
    }
  });
});
