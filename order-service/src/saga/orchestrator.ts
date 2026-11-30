import { v5 as uuidv5 } from "uuid";
import {
  applySagaEvent,
  cancelOrdersOfDeletedAccount,
  type SagaEvent,
} from "../application/orderSaga.js";
import { eraseCustomerOrders } from "../db/orders.js";
import { parseEnvelope } from "../messaging/massTransit.js";
import { isUuid } from "../http.js";
import { logger } from "../observability.js";

/** Reads the order id from camelCase or PascalCase payloads; anything that is not a UUID is ignored. */
function orderIdOf(message: Record<string, unknown>): string | undefined {
  const orderId = (message.orderId ?? message.OrderId) as string | undefined;
  return isUuid(orderId) ? orderId : undefined;
}

function reasonOf(message: Record<string, unknown>): string | undefined {
  return (
    (message.reason as string | undefined) ??
    (message.Reason as string | undefined)
  );
}

function trackingNumberOf(
  message: Record<string, unknown>,
): string | undefined {
  const trackingNumber = message.trackingNumber || message.TrackingNumber;
  return trackingNumber as string | undefined;
}

/** The envelope of a broker message as parseEnvelope reads it. */
type Envelope = ReturnType<typeof parseEnvelope>;

/** Short name of identity-service's event for a deleted account. */
const USER_DELETED = "UserDeletedEvent";

/** Reads a broker message, or null when it is not JSON. */
function readEnvelope(body: Buffer): Envelope | null {
  try {
    return parseEnvelope(body);
  } catch {
    return null;
  }
}

/**
 * Turns an envelope into a SagaEvent, or null when it is unusable (no type, no order id).
 * Unusable messages are acknowledged and dropped by the caller.
 */
function toSagaEvent(envelope: Envelope): SagaEvent | null {
  const message = envelope.message as Record<string, unknown>;
  const orderId = orderIdOf(message);
  if (!envelope.type || !orderId) return null;

  // Without a MassTransit messageId, derive a stable one so a redelivered event is still de-duplicated.
  const messageId = isUuid(envelope.messageId)
    ? envelope.messageId
    : uuidv5(`${envelope.type}:${orderId}`, uuidv5.URL);
  return {
    type: envelope.type,
    messageId,
    orderId,
    reason: reasonOf(message),
    trackingNumber: trackingNumberOf(message),
  };
}

/**
 * The id of the deleted account in a UserDeletedEvent, in the lowercase form customer_id has in the
 * database. Undefined when the message carries no usable id; such a message is acknowledged and dropped.
 */
export function deletedUserIdOf(envelope: Envelope): string | undefined {
  const message = (envelope.message ?? {}) as Record<string, unknown>;
  const userId = message.userId ?? message.UserId;
  return isUuid(userId) ? userId.toLowerCase() : undefined;
}

/**
 * A deleted account: stops its unfinished orders (stock released, payment refunded) and removes the
 * finished ones. The orders stopped here are removed by the second announcement, once their compensation
 * has had time to arrive. A repeat of the event finds nothing to do.
 */
async function eraseDeletedAccount(envelope: Envelope): Promise<void> {
  const userId = deletedUserIdOf(envelope);
  if (!userId) return;
  const cancelled = await cancelOrdersOfDeletedAccount(userId);
  const erased = await eraseCustomerOrders(userId);
  if (cancelled > 0 || erased > 0) {
    logger.info({ cancelled, erased }, "Cancelled and erased the orders of a deleted account");
  }
}

/**
 * Handles one message of the saga queue. A saga event is parsed and handed to the applySagaEvent use case,
 * where the Order aggregate decides: Submitted → StockReserved → Shipping → Completed, or → Failed with
 * compensation. A UserDeletedEvent from identity-service cancels that account's unfinished orders and
 * removes its finished ones instead.
 */
export async function handleSagaMessage(body: Buffer): Promise<void> {
  const envelope = readEnvelope(body);
  if (!envelope) return;
  if (envelope.type === USER_DELETED) {
    await eraseDeletedAccount(envelope);
    return;
  }
  const event = toSagaEvent(envelope);
  if (event) await applySagaEvent(event);
}
