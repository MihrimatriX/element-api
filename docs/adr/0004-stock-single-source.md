# ADR: Stock has one owner; the catalogue shows a versioned copy

- **Status:** Accepted
- **Date:** 2026-11-30
- **Context:** Two services had stock figures. inventory-service reserves and deducts stock for orders (default 100,000 g per symbol). catalog-service still had `StockWeightGrams` and `ReservedWeightGrams` on every element from the days when it reserved stock itself; nothing updated them any more, so the element pages, the ticker and the market board showed the seed value forever, while an order was checked against a different number. The same columns also served as the market depth of the price model.

## Decision

inventory-service is the only owner of stock. catalog-service keeps a copy for display and never decides anything from it.

- **Events carry the state.** After every stock change inventory-service queues `StockLevelsChangedEvent` in its outbox, in the same transaction as the change. The event holds the stored level of each changed symbol, not a delta.
- **A version orders the levels.** Each `stock_items` row has a `version` that the database raises by one per change. The copy stores it (`StockVersion`) and ignores a level older than the one it has. Delivery is at least once and the relay orders rows by transaction start, so levels can arrive twice or out of order; with full state plus a version that does not matter.
- **A read of the whole shelf closes the gaps.** `GET /api/v1/stock` returns every stock row and the default for the rest. The catalogue reads it at startup and every five minutes. That covers the first start, symbols that never changed, and an event parked after its retries. inventory-service declares the event's exchange itself: its relay stops at a row it cannot publish, and an exchange that only exists once a subscriber has started would hold back the saga replies behind it.
- **The price model gets its own depth.** `MarketDepthGrams` belongs to the catalogue and was copied from the stock at migration time, so prices move as before.

Options not taken:

- *Catalogue asks inventory on every read.* Always fresh, but every element page and the 118-row board would depend on a second service and a network call; the catalogue is the most read service and is cached for 5 s.
- *Drop stock from the catalogue API and let clients call inventory.* Cleanest ownership, but it breaks `availableStock`, the `inStock` filter and the statistics for every API client.
- *Events with deltas (+5 g, -5 g).* Smaller messages, but one lost or repeated event corrupts the copy for good.

## Consequences

- The catalogue's stock is eventually consistent: normally under a second behind, at most five minutes after a lost event. The order pre-check and the reservation keep reading inventory-service directly.
- inventory-service writes about twice as many outbox rows (a level next to each saga reply). Published rows are deleted after 7 days at startup, as before.
- This is a deliberate change to a service that [ADR 0002](0002-java-wallet-inventory.md) lists as rarely touched: the owner of the data has to be the one that announces it.
- Versions only go backwards if the inventory database is rebuilt while the catalogue's is kept. The copy then needs a manual reset (`UPDATE "ChemicalElements" SET "StockVersion" = 0`, restart the catalogue).
- A new reader of stock subscribes to the event and reads the shelf once; it does not need its own rules.
