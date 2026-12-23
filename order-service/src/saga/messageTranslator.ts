import { v5 as uuidv5 } from "uuid";
import type { OrderSaga } from "../application/orderSaga.js";
import { isUuid, parseCustomerId, parseOrderId, type CustomerId, type OrderId } from "../domain/ids.js";
import type { SagaEvent } from "../domain/sagaTransitions.js";
import { parseEnvelope, type Envelope } from "../contracts/massTransit.js";
import { UnusableMessageError, type MessageHandler } from "../messaging/sagaConsumer.js";
import { logger } from "../observability.js";

/** identity-service's event for a deleted account. */
const USER_DELETED = "UserDeletedEvent";

/** A payload field in camelCase (as MassTransit writes it) or PascalCase (a hand-made message). */
function fieldOf(envelope: Envelope, name: string): unknown {
  const message = (envelope.message ?? {}) as Record<string, unknown>;
  return message[name] ?? message[name[0].toUpperCase() + name.slice(1)];
}

function textOf(envelope: Envelope, name: string): string | null {
  const value = fieldOf(envelope, name);
  return typeof value === "string" ? value : null;
}

function readEnvelope(body: Buffer): Envelope {
  try {
    return parseEnvelope(body);
  } catch (cause) {
    throw new UnusableMessageError("Message is not JSON.", { cause });
  }
}

/** The envelope as an event of the purchase saga, or null for a type the saga has no use for. */
export function sagaEventOf(envelope: Envelope): SagaEvent | null {
  switch (envelope.type) {
    case "StockReservedEvent":
    case "PaymentProcessedEvent":
      return { type: envelope.type };
    case "StockReservationFailedEvent":
    case "PaymentFailedEvent":
    case "ShipmentFailedEvent":
      return { type: envelope.type, reason: textOf(envelope, "reason") };
    case "ShipmentDispatchedEvent":
      return { type: envelope.type, trackingNumber: textOf(envelope, "trackingNumber") || null };
    default:
      return null;
  }
}

/** The deleted account's id in the lower-case form orders are stored under. */
export function deletedUserIdOf(envelope: Envelope): CustomerId | null {
  return parseCustomerId(fieldOf(envelope, "userId"));
}

/** Without a MassTransit messageId, a stable one is derived, so a redelivered event is still de-duplicated. */
function messageIdOf(envelope: Envelope, orderId: OrderId): string {
  return isUuid(envelope.messageId)
    ? envelope.messageId
    : uuidv5(`${envelope.type}:${orderId}`, uuidv5.URL);
}

/**
 * Adapter from the saga queue to the use cases: reads the envelope, translates it into the order context's
 * own words and calls one use case. It decides nothing about orders. Throws UnusableMessageError when the
 * message cannot be read or does not say which order or account it is about.
 */
export function createSagaMessageHandler(saga: OrderSaga): MessageHandler {
  return async (body) => {
    const envelope = readEnvelope(body);
    if (envelope.type === USER_DELETED) {
      const customerId = deletedUserIdOf(envelope);
      if (!customerId) throw new UnusableMessageError(`${USER_DELETED} without a user id.`);
      const stopped = await saga.closeAccount(customerId);
      if (stopped > 0) logger.info({ stopped }, "Stopped the open orders of a deleted account");
      return;
    }

    const event = sagaEventOf(envelope);
    if (!event) return;
    const orderId = parseOrderId(fieldOf(envelope, "orderId"));
    if (!orderId) throw new UnusableMessageError(`${event.type} without an order id.`);
    await saga.applyEvent(orderId, event, {
      messageId: messageIdOf(envelope, orderId),
      eventType: event.type,
    });
  };
}
