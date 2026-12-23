# ADR: Prices leave the catalogue as one event; the stream and the webhook are best effort

- **Status:** Accepted
- **Date:** 2026-11-30
- **Context:** The catalogue wrote one event per element on every simulator tick (118 events every 15 s, about 680,000 outbox rows a day) and nothing consumed them. The web app polled the board every 12 to 30 s. The API accepted webhook subscriptions for `price.updated`, but nothing was ever delivered, and the list notification-service reads its subscribers from returned the 10 oldest rows of the whole platform.

## Decision

A price is a value that is replaced within seconds. Everything that carries it is built for the latest value, not for every value.

- **One event per change.** catalog-service publishes `ElementPricesChangedEvent` with every price that changed together: all elements on a tick, one element after a sale. It still goes through the outbox, so a price that was committed is announced.
- **The browser gets a stream.** `GET /api/v1/market/stream` (Server-Sent Events) is fed from the bus through a queue of its own per catalogue process, so every replica serves every change. A slow client loses old frames, a full replica answers 503, the gateway allows 20 open streams per address. The web app keeps polling whenever the stream is not live.
- **Servers get a webhook.** notification-service takes the events in batches, keeps the latest price per element and sends one `price.updated` body to every subscriber. Batching makes a tick and the sales around it one delivery, and turns a backlog into one delivery instead of a queue of old prices.
- **Subscribers are read in pages.** `GET /api/v1/internal/webhooks` pages by primary key (`after`, `limit`). An order event still goes to the at most 10 hooks of one customer; a price event walks every page.
- **No retries for prices.** A hook gets one attempt per delivery. A page that cannot be read ends the round. Events older than 30 s are dropped, and the broker drops a price event nobody took after 60 s. Retrying would deliver an old price late; the next tick carries every price again.
- **Dead hooks cool off.** After 3 failed deliveries in a row a hook is left out for 10 minutes, then tried once. A broadcast runs on every tick for ever, so without this every abandoned endpoint would hold one of 20 delivery slots for its 4 s timeout on each round. Since 2026-12-23 an answer that takes longer than 2 s counts as a failure too, also a 200, and order events use the same record: once a hook has failed 3 times in a row, at most 8 order events wait for it and the others skip it. Before, 300 events for one customer's dead hook delayed the next customer by 72 s.

Options not taken:

- *WebSocket or SignalR for the browser.* Prices only flow one way; SSE needs no client library, passes the proxy as plain HTTP and reconnects by itself.
- *Feed the stream from memory inside the catalogue.* Simpler, but a second replica would not see the first one's price changes.
- *The same retry and parking as `order.updated`.* An order update must arrive; a price is stale after one tick. Durable webhook delivery (a delivery table, backoff) stays deferred, see [SIMPLIFICATION-ROADMAP.md](SIMPLIFICATION-ROADMAP.md).
- *One webhook per element, or one event per subscriber published by identity.* Both multiply messages by the number of elements or subscribers for the same information.

## Consequences

- A subscriber can miss a delivery and is healed by the next one. `price.updated` is a signal to read from, not a ledger; the developer page says so.
- Delivery time grows with the number of slow subscribers: one round at a time, 20 POSTs in flight. Rounds that take longer than a tick are merged, so subscribers get fewer, not later, updates. Past a few thousand subscribers the walk needs more than one consumer.
- The cool-off lives in memory. A restart gives every dead hook three more attempts, and nothing disables a hook for good or tells its owner.
- Anyone with an account can point up to 10 hooks at any public HTTPS address, which then receives a small POST every 15 s. The address is not asked to confirm the subscription. Verifying endpoints is the next step if this is abused.
- The queue `notification-price-updates` has a message TTL. Changing that argument later means deleting the queue first.
