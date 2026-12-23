/** Where an order can be. Completed and Failed are final; every other status waits for another service. */
export type OrderStatus = WaitingStatus | FinishedStatus;
export type WaitingStatus = (typeof WAITING_STATUSES)[number];
export type FinishedStatus = (typeof FINISHED_STATUSES)[number];

export const WAITING_STATUSES = ["Submitted", "StockReserved", "Shipping"] as const;
export const FINISHED_STATUSES = ["Completed", "Failed"] as const;

/** What the other services answer during a purchase. The names are the published ones (shared-lib/Events). */
export type SagaEvent =
  | { readonly type: "StockReservedEvent" | "PaymentProcessedEvent" }
  | {
      readonly type: "StockReservationFailedEvent" | "PaymentFailedEvent" | "ShipmentFailedEvent";
      readonly reason: string | null;
    }
  | { readonly type: "ShipmentDispatchedEvent"; readonly trackingNumber: string | null };

export type SagaEventType = SagaEvent["type"];

/** What an order does about an event. */
export type SagaReaction =
  | "request-payment"
  | "request-shipment"
  | "complete"
  | "fail"
  | "release-stock"
  | "refund-payment"
  | "ignore";

/**
 * The whole purchase saga. A pair that is not listed is ignored: the event is late, repeated or out of order.
 * A Failed order stays failed, but a reservation or a debit that arrives afterwards is undone.
 */
const REACTIONS: Readonly<Record<OrderStatus, Partial<Record<SagaEventType, SagaReaction>>>> = {
  Submitted: {
    StockReservedEvent: "request-payment",
    StockReservationFailedEvent: "fail",
  },
  StockReserved: {
    PaymentProcessedEvent: "request-shipment",
    PaymentFailedEvent: "fail",
  },
  Shipping: {
    ShipmentDispatchedEvent: "complete",
    ShipmentFailedEvent: "fail",
  },
  Completed: {},
  Failed: {
    StockReservedEvent: "release-stock",
    PaymentProcessedEvent: "refund-payment",
  },
};

export function sagaReaction(status: OrderStatus, event: SagaEventType): SagaReaction {
  // `?.`: a row from before the status CHECK may hold a word this version does not know. It never moves.
  return REACTIONS[status]?.[event] ?? "ignore";
}

/** States that wait for another service and therefore have a deadline; a finished order never times out. */
export function sagaCanTimeOut(status: OrderStatus): boolean {
  return (WAITING_STATUSES as readonly OrderStatus[]).includes(status);
}

/**
 * States in which the customer may still cancel: stock may be held and the payment may be taken, both of
 * which the saga knows how to undo, but nothing has been handed to shipping yet.
 */
export function sagaCustomerCanCancel(status: OrderStatus): boolean {
  return status === "Submitted" || status === "StockReserved";
}
