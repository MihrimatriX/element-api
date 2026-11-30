# ADR: A deleted account is announced on the bus, twice, and every service deletes its own rows

- **Status:** Accepted
- **Date:** 2026-11-30
- **Updated by:** [ADR 0008](./0008-order-cancellation-is-a-failed-order.md). Orders in flight are no longer left alone: order-service stops them when the deletion is announced. The known gap below is narrowed to a short race.
- **Context:** `POST /api/v1/auth/delete` removed the account, its keys, webhooks and learning records from identity-service and nothing else. The wallet, the orders and the shipments stayed in three other databases under the customer id for ever, and the settings page said so. identity-service had no connection to the broker at all.

## Decision

- **One event.** identity-service publishes `UserDeletedEvent(UserId, DeletedAt)`. It carries the id and nothing about the person.
- **Written with the delete.** The event goes through the MassTransit outbox of the identity database, in the same `SaveChanges` as the delete. An account that is gone is announced, also when the broker is down at that moment; a delete that fails announces nothing.
- **Each service deletes what it owns.** wallet-service removes the wallet, the holdings and the ledger; shipment-service removes the shipments; order-service removes the finished orders with their saga rows, dedupe marks and published outbox rows. Rows are deleted, not anonymised: no report or invariant needs them once the account is gone. inventory, catalogue and notification store nothing per customer.
- **Announced twice.** identity-service keeps one row per deletion (`AccountErasures`) and publishes the same event again after `AccountErasure:FollowUpAfter` (30 minutes). The consumers are plain deletes, so a repeat is harmless and needs no inbox.
- **Orders in flight are left alone.** (Changed by ADR 0008: they are stopped first, then wait as Failed orders.) order-service deletes an order only when it is Completed or Failed and has been so for 10 minutes. The saga needs the row until then: reserved stock is confirmed or released and a charge is kept or refunded only when the saga ends, and a late reply for a Failed order still has to find it.
- **Sign-in does not depend on the broker.** The bus health check of identity-service reports Degraded, not Unhealthy, and compose starts the service without waiting for a healthy broker.

Why twice: the gateway asks identity-service about the API key on every request, so a deleted account cannot start anything new. But an order that was in flight at the moment of the delete keeps running. Its messages reach the wallet, the shipment service and the order table after the first announcement, and the wallet opens a new wallet for a customer it no longer knows. A saga ends within 7 minutes (120 + 120 + 180 s timeouts), order-service waits 10 more, and the second announcement at 30 minutes removes what was written in between.

Options not taken:

- *A tombstone in every service that refuses writes for a deleted customer.* It closes the window instead of cleaning up after it, but it puts a table and a check into three codebases in three languages, changes how the saga fails, and keeps the id in four places instead of one.
- *Cancel the customer's orders first and delete when the saga has compensated.* The right answer if deleting had to be immediate everywhere; it needs a cancel command the saga does not have yet (planned with order cancellation). The cancel-first half was added by ADR 0008; the delete still waits for the second announcement.
- *identity-service calls the other services over HTTP.* The delete would depend on three services being up, or need its own retry store, which is what the outbox already is.
- *Anonymise instead of delete.* Keeps order statistics, but the customer id is the only personal thing in those rows and nothing reads them afterwards.

## Consequences

- Deletion in the other services is eventual: seconds for most accounts, about half an hour when an order was in flight. The settings page says so.
- identity-service keeps the id of a deleted account for 30 days after the second announcement (`AccountErasures`), then the row is purged. It is the only trace left by design.
- A consumer that is down when an event is published still gets it: the queues are durable. A service deployed for the first time after a deletion never hears of it. Deploy the consumers together with, or before, identity-service.
- Known gap: if the account is deleted between the payment and the delivery of an order, `AssetsCreditedEvent` finds no payment in the wallet and is parked in `wallet-service_failed` with the customer id in it. The message can be purged; the tombstone or the cancel-first option would close this. Since ADR 0008 the order is stopped when order-service hears of the deletion, so this only happens when the order completes in the instant before that.
- Logs and metrics are not touched. The new code logs counts, never the id.
- The data export still covers identity-service only (profile, learning, masked keys, webhooks); its scope note says that the other services' data is deleted with the account.
- `FollowUpAfter` must stay longer than the longest saga plus the 10 minutes order-service waits. Raising the saga timeouts means raising it too.
