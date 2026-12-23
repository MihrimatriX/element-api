import type { Order, OrderEvent, OrderFacts } from "../domain/order.js";
import { ELEMENTAL_SLUG } from "../domain/product.js";
import type { OrderStatus } from "../domain/sagaTransitions.js";

/**
 * The events this service publishes, as shared-lib/Events declares them. This is the published language:
 * inventory, wallet, shipment, catalog and notification read it, so a field never changes silently.
 * Grams and KREDI are JSON numbers.
 */
export interface PublishedEvents {
  UpdateOrderStatusEvent: {
    orderId: string;
    customerId: string;
    status: OrderStatus;
    errorMessage: string | null;
    trackingNumber?: string | null;
  };
  OrderSubmittedEvent: Purchase & { totalPrice: number };
  PaymentRequestedEvent: Purchase & { amount: number };
  ShipmentRequestedEvent: Purchase;
  AssetsCreditedEvent: Purchase & { totalPrice: number; compoundSlug: string; productLabel: string | null };
  OrderCompletedEvent: Omit<Purchase, "customerId">;
  OrderStockReleaseEvent: Omit<Purchase, "customerId">;
  PaymentRefundRequestedEvent: Purchase;
}

interface Purchase {
  orderId: string;
  customerId: string;
  elementSymbol: string;
  quantity: number;
}

export type PublishedEventType = keyof PublishedEvents;

/** One wire event: its type and exactly the payload that type has. */
export type IntegrationEvent = {
  [Type in PublishedEventType]: { readonly type: Type; readonly payload: PublishedEvents[Type] };
}[PublishedEventType];

/** Everything the order decided, translated for the other services, in the order it was decided. */
export function integrationEventsOf(order: Order): IntegrationEvent[] {
  return order.events.flatMap((event) => translate(event, order.facts));
}

function translate(event: OrderEvent, facts: OrderFacts): IntegrationEvent[] {
  const orderId = facts.id;
  const customerId = facts.customerId;
  const goods = { orderId, elementSymbol: facts.elementSymbol, quantity: facts.quantity.toNumber() };
  const purchase = { ...goods, customerId };
  const totalPrice = facts.totalPrice.toNumber();

  switch (event.type) {
    case "StatusChanged": {
      const { type: _, reason, ...change } = event;
      return [{ type: "UpdateOrderStatusEvent", payload: { orderId, customerId, errorMessage: reason, ...change } }];
    }
    case "OrderPlaced":
      return [{ type: "OrderSubmittedEvent", payload: { ...purchase, totalPrice } }];
    case "PaymentRequested":
      return [{ type: "PaymentRequestedEvent", payload: { ...purchase, amount: totalPrice } }];
    case "ShipmentRequested":
      return [{ type: "ShipmentRequestedEvent", payload: purchase }];
    case "OrderCompleted": {
      const compoundSlug = facts.compoundSlug ?? ELEMENTAL_SLUG;
      const asset = { ...purchase, totalPrice, compoundSlug, productLabel: facts.productLabel };
      // Wallet books the grams, inventory takes them off the shelf.
      return [
        { type: "AssetsCreditedEvent", payload: asset },
        { type: "OrderCompletedEvent", payload: goods },
      ];
    }
    case "StockReleaseRequested":
      return [{ type: "OrderStockReleaseEvent", payload: goods }];
    case "RefundRequested":
      return [{ type: "PaymentRefundRequestedEvent", payload: purchase }];
    default:
      return event satisfies never;
  }
}
