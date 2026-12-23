import { Grams, Kredi } from "./amounts.js";
import { Decimal } from "./decimal.js";
import type { CustomerId, ElementSymbol, OrderId } from "./ids.js";
import {
  sagaCanTimeOut,
  sagaCustomerCanCancel,
  sagaReaction,
  type OrderStatus,
  type SagaEvent,
} from "./sagaTransitions.js";

/** Largest mass one order may ask for. */
export const MAX_ORDER_GRAMS = Grams.of(1_000_000);
/** A JSON number this close to four decimals is one that picked up binary noise on the way (0.1 + 0.2). */
const FLOAT_NOISE = 1e-10;

const PAYMENT_FAILED_REASON = "Payment failed";
const CANCELLED_BY_CUSTOMER_REASON = "Cancelled by customer";
/** Also stored with the order, where db/schema.ts looks for it: change the text only together with that. */
export const ACCOUNT_DELETED_REASON = "Account deleted";

/**
 * Who asks for a cancellation. The customer may cancel until the order is handed to shipping;
 * the order of a deleted account is stopped in any unfinished state.
 */
export type CancelRequester = "customer" | "account-deleted";

/**
 * What a cancellation did: "cancelled" failed the order and queued its compensation, "already-failed"
 * found the order rolled back before, "too-late" found it shipping or delivered and left it alone.
 */
export type CancelOutcome = "cancelled" | "already-failed" | "too-late";

/** What the order decided. The outbox adapter turns each into the wire events of shared-lib/Events. */
export type OrderEvent =
  | {
      readonly type: "StatusChanged";
      readonly status: OrderStatus;
      readonly reason: string | null;
      /** Absent on placement and on a timeout, whose status events have never carried the field. */
      readonly trackingNumber?: string | null;
    }
  | { readonly type: "OrderPlaced" }
  | { readonly type: "PaymentRequested" }
  | { readonly type: "ShipmentRequested" }
  | { readonly type: "OrderCompleted" }
  | { readonly type: "StockReleaseRequested" }
  | { readonly type: "RefundRequested" };

/** What the order is about. Fixed once placed. */
export interface OrderFacts {
  readonly id: OrderId;
  readonly customerId: CustomerId;
  readonly elementSymbol: ElementSymbol;
  readonly quantity: Grams;
  readonly totalPrice: Kredi;
  readonly compoundSlug: string | null;
  readonly compoundFormula: string | null;
  readonly productLabel: string | null;
  readonly placedAt: Date;
}

/** An order that breaks a placement rule. The use case checks first, so reaching this is a bug. */
export class InvalidOrderError extends Error {}

/**
 * A priced total may be ordered when it is above zero and at most the credit limit. The limit is a setting
 * shared with the wallet, which refuses a larger debit too, so whoever asks passes it in.
 */
export function isOrderTotalAllowed(total: Kredi, creditLimit: Kredi): boolean {
  return total.isPositive && !total.isGreaterThan(creditLimit);
}

/** An order asks for more than nothing and at most MAX_ORDER_GRAMS. */
export function isOrderQuantityAllowed(grams: Grams): boolean {
  return grams.isPositive && !grams.isGreaterThan(MAX_ORDER_GRAMS);
}

/** The grams a customer asks for, or null when it is not a number of at most four decimals an order may have. */
export function parseOrderQuantity(value: unknown): Grams | null {
  if (typeof value !== "number") return null;
  const decimal = Decimal.parse(value);
  if (!decimal) return null;
  const grams = Grams.of(decimal);
  const hasFourDecimals = Math.abs(grams.toNumber() - value) < FLOAT_NOISE;
  return hasFourDecimals && isOrderQuantityAllowed(grams) ? grams : null;
}

/**
 * Aggregate root of the order context: one order's saga status and the rules for moving it.
 * The status only changes through place/apply/cancel/expire, which follow the matrix in sagaTransitions.ts,
 * so "allowed transitions only, terminal states final, compensation only with the one Failed transition"
 * are checked in one place. Each decision appends its outgoing events to `events`; the application layer
 * loads the order under a row lock and stores the new state and those events in one transaction.
 */
export class Order {
  readonly #events: OrderEvent[] = [];
  #status: OrderStatus;
  #trackingNumber: string | null;
  #failureReason: string | null = null;
  #statusChanged = false;

  private constructor(
    readonly facts: OrderFacts,
    status: OrderStatus,
    trackingNumber: string | null,
  ) {
    this.#status = status;
    this.#trackingNumber = trackingNumber;
  }

  /** A new order in Submitted; refuses a quantity or a total an order may not have. */
  static place(facts: OrderFacts, creditLimit: Kredi): Order {
    if (!isOrderQuantityAllowed(facts.quantity) || !isOrderTotalAllowed(facts.totalPrice, creditLimit)) {
      throw new InvalidOrderError(`Order ${facts.id}: invalid quantity or total.`);
    }
    const order = new Order(facts, "Submitted", null);
    order.#events.push(
      { type: "StatusChanged", status: "Submitted", reason: null },
      { type: "OrderPlaced" },
    );
    return order;
  }

  /** An order loaded from storage. Not re-validated, so a legacy row can still finish its saga. */
  static restore(facts: OrderFacts, status: OrderStatus, trackingNumber: string | null): Order {
    return new Order(facts, status, trackingNumber);
  }

  get status(): OrderStatus {
    return this.#status;
  }

  get trackingNumber(): string | null {
    return this.#trackingNumber;
  }

  /** Why the order failed in this unit of work; null when it did not fail here. */
  get failureReason(): string | null {
    return this.#failureReason;
  }

  /** True when a decision moved the order to another status, so its state must be saved. */
  get statusChanged(): boolean {
    return this.#statusChanged;
  }

  /** Events decided since the order was placed or loaded, in publish order. */
  get events(): readonly OrderEvent[] {
    return this.#events;
  }

  /**
   * Applies a saga event. An event that does not fit the current status (late, duplicate or out of order)
   * changes nothing; on a Failed order a late reservation or debit only gets its own compensation.
   * The credit limit is the one in force now: it may have been lowered since the order was placed.
   */
  apply(event: SagaEvent, creditLimit: Kredi): void {
    const reaction = sagaReaction(this.#status, event.type);
    switch (reaction) {
      case "request-payment":
        return this.#requestPayment(creditLimit);
      case "request-shipment":
        return this.#requestShipment();
      case "complete":
        return this.#complete("trackingNumber" in event ? event.trackingNumber : null);
      case "fail":
        return this.#fail(failureReasonOf(event));
      case "release-stock":
        return this.#releaseStock();
      case "refund-payment":
        return this.#refundPayment();
      case "ignore":
        return;
      default:
        return reaction satisfies never;
    }
  }

  /**
   * Cancels the order: it fails with the requester's reason and compensates like any other failure, so
   * held stock is released and a payment is refunded, also when the debit only arrives afterwards.
   * A cancelled order is a Failed order; no saga event can move it on.
   */
  cancel(by: CancelRequester): CancelOutcome {
    if (this.#status === "Failed") return "already-failed";
    // A deleted account has nobody left to deliver to, so its order is stopped while it still waits
    // for any service; a customer who is still there gets what is already on its way.
    const isCustomer = by === "customer";
    const canCancel = isCustomer ? sagaCustomerCanCancel(this.#status) : sagaCanTimeOut(this.#status);
    if (!canCancel) return "too-late";
    this.#fail(isCustomer ? CANCELLED_BY_CUSTOMER_REASON : ACCOUNT_DELETED_REASON);
    return "cancelled";
  }

  /** The saga missed its state deadline: fail and compensate. Returns false for a finished order. */
  expire(): boolean {
    if (!sagaCanTimeOut(this.#status)) return false;
    this.#fail(`Saga timed out in state ${this.#status}`, {});
    return true;
  }

  /** Stock is held: ask wallet to charge the customer, or fail when the total is over the credit limit. */
  #requestPayment(creditLimit: Kredi): void {
    this.#moveTo("StockReserved");
    if (this.facts.totalPrice.isGreaterThan(creditLimit)) {
      this.#fail(`Credit limit exceeded (${creditLimit.toNumber()} KREDI limit).`);
      return;
    }
    this.#events.push({ type: "PaymentRequested" });
  }

  #requestShipment(): void {
    this.#moveTo("Shipping");
    this.#events.push({ type: "ShipmentRequested" });
  }

  /** Shipment dispatched: keep the tracking number and tell wallet and inventory to finalise the order. */
  #complete(trackingNumber: string | null): void {
    this.#trackingNumber = trackingNumber ?? this.#trackingNumber;
    this.#moveTo("Completed", null, { trackingNumber });
    this.#events.push({ type: "OrderCompleted" });
  }

  /** The one way into Failed: release the reserved stock and refund any payment. */
  #fail(reason: string | null, tracking?: { trackingNumber?: null }): void {
    this.#moveTo("Failed", reason, tracking);
    this.#releaseStock();
    this.#refundPayment();
  }

  #moveTo(
    status: OrderStatus,
    reason: string | null = null,
    tracking: { trackingNumber?: string | null } = { trackingNumber: null },
  ): void {
    this.#status = status;
    this.#failureReason = reason;
    this.#statusChanged = true;
    this.#events.push({ type: "StatusChanged", status, reason, ...tracking });
  }

  /** Compensation: inventory frees the order's reserved grams. */
  #releaseStock(): void {
    this.#events.push({ type: "StockReleaseRequested" });
  }

  /** Compensation: wallet returns any credits charged (idempotent per order on wallet's side). */
  #refundPayment(): void {
    this.#events.push({ type: "RefundRequested" });
  }
}

/** The reason a failure event gives; a payment failure always tells the customer something. */
function failureReasonOf(event: SagaEvent): string | null {
  const reason = "reason" in event ? event.reason : null;
  return reason ?? (event.type === "PaymentFailedEvent" ? PAYMENT_FAILED_REASON : null);
}
