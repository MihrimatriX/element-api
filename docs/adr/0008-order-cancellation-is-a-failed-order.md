# ADR: An order is cancelled by failing it: by the customer until it ships, for a deleted account in any unfinished state

- **Status:** Accepted
- **Date:** 2026-11-30
- **Context:** The saga could end an order early in one way only: fail it and compensate (release the stock, ask the wallet for a refund). A failed reservation, a refused payment and a timeout all take that path. A customer had no way to stop an order, so an order that waited for a service that was down could only time out, after up to 120 seconds per state. ADR 0006 also left a gap: an order in flight kept running after its account was deleted, and named "cancel first" as the fix.

## Decision

- **Cancelling is failing.** `Order.cancel` takes the same single path into `Failed` as every other failure, with the reason `Cancelled by customer` or `Account deleted`. Compensation is therefore the same and happens once: one `OrderStockReleaseEvent`, one `PaymentRefundRequestedEvent`. There is no new status and no new event, and inventory, wallet and shipment are not changed.
- **A customer may cancel in `Submitted` and `StockReserved`**, that is until the payment is confirmed and the shipment is requested. `POST /api/v1/orders/{id}/cancel` answers 200 with the order, also when it is already `Failed`, so a retry is safe. It answers 409 with `reason: ORDER_NOT_CANCELLABLE` and `orderStatus` once the order is `Shipping` or `Completed`, and 404 for an unknown order or somebody else's.
- **A deleted account's orders are stopped in every unfinished state, `Shipping` included.** order-service does this when `UserDeletedEvent` arrives, before it erases the finished orders. Nobody is left to receive the grams.
- **The row lock decides a race.** A cancel and a saga event both lock the order row first. If the payment reply wins, the order is `Shipping` and the cancel gets 409. If the cancel wins, the late `PaymentProcessedEvent` finds a `Failed` order and the refund is requested again, exactly as after a timeout; a late `ShipmentDispatchedEvent` changes nothing and credits nothing.
- **The web offers "İptal et" on orders it sees in a cancellable state** and shows the result with the label it already had for failed orders, "İptal". The service has the final say; the page turns a 409 into "too late, it shipped".

Options not taken:

- *A `Cancelled` status.* It would say in the status why the order ended. But the status is a closed list in the database check, the saga matrix, the stats, the notification texts and the web labels, and the web already shows `Failed` as "İptal". The reason travels in `UpdateOrderStatusEvent.ErrorMessage` (so a webhook receives it) and is stored in `saga_state.error_message`. Worth adding when a page has to tell "you cancelled" from "it failed".
- *`DELETE /api/v1/orders/{id}`.* Nothing is deleted: the order stays in the list. A `POST` on `/cancel` says what happens and is safe to repeat.
- *Let the customer cancel during `Shipping`.* The shipment service has no way to call a shipment back, so the grams could still arrive after the refund. It needs a recall command there first. For a deleted account the question does not arise, because everything it owns is erased.
- *Make the wallet drop a credit for an account it has erased.* It would close the last race below. It needs either the list of deleted ids that ADR 0006 declined, or a wallet that silently drops a credit without a payment, which is the check that catches a real double delivery.

## Consequences

- A healthy order leaves `Submitted` and `StockReserved` in well under a second, so the button is mostly for orders that wait: a service is down or the broker is slow.
- Cancelling is asynchronous like the rest of the saga. The answer says `Failed` at once; the stock and the credit come back a moment later over the bus. An order that was never charged gets a zero-amount refund line in the wallet, which the ledger endpoint does not list.
- A cancelled order counts as `Failed` in `/api/v1/orders/stats`.
- **The gap of ADR 0006 is narrowed, not closed.** An account deleted between payment and delivery used to leave an `AssetsCreditedEvent` parked in `wallet-service_failed` whenever the delivery came later, which could be minutes with a slow shipment service. Now the order is stopped when order-service hears of the deletion. What is left is a race of well under a second: the order completes just before order-service handles `UserDeletedEvent`, while the wallet has already erased the account. The parked message carries the customer id and can be purged, as before.
- The stopped order of a deleted account stays as a `Failed` row for the 10 minutes of ADR 0006, so late replies still find it, and the second announcement removes it. The half hour of ADR 0006 is unchanged.
- The rule "who may cancel when" lives in `sagaTransitions.ts` (`sagaCustomerCanCancel`); the web mirrors it in `canCancelOrder`. Change both together.
