# ADR: Service layering, transactional outbox and test-first domain rules

- **Status:** Accepted
- **Date:** 2026-10-22
- **Sharpened by:** [ADR 0011](./0011-engineering-standard.md) (2026-12-23), which turns these rules into a standard for every service. The rollout table below was brought up to date then.
- **Context:** The project is a pilot for microservice practice (SOLID, ACID, DDD, TDD). Service boundaries were already right (one database per service, events between them), but inside the services business rules were spread over controllers, listeners and SQL; Java and .NET services published events in or after their database transaction (dual write); several money and stock paths had no tests. wallet-service is the reference implementation of this ADR.

## Decision

### 1. Layers, dependencies pointing inwards

| Layer | Holds | May depend on |
|---|---|---|
| `domain` | Aggregates, entities, value objects, domain rules | nothing (no framework, SQL or broker) |
| `application` | One use case per method; ports (`*Repository`, `Outbox`) as interfaces | `domain` |
| `infrastructure` / `messaging` / `web` | JDBC/EF adapters implementing the ports; HTTP controllers and queue listeners that parse input and call a use case | `application`, `domain` |

Controllers and listeners authenticate, validate and translate; they do not decide. Repositories store and load; they do not decide. The aggregate decides.

### 2. Tactical DDD only where there are invariants

Model aggregates and value objects where the service protects a rule that can be broken: balance never negative, stock never oversold, an order moving only along allowed transitions. Read-only or pass-through services (science, compound, gateway) stay simple: SOLID and tests, no aggregates. A layer without a rule to protect is cost without benefit.

### 3. ACID rules

- **One use case = one database transaction.** Its boundary is visible in the application service (`TransactionTemplate`, `IDbContextTransaction`, `BEGIN … COMMIT`), not hidden on a listener.
- **Lock the aggregate row first** (`SELECT … FOR UPDATE`), then read anything the decision depends on.
- **Inbox:** record the delivery id (`processed_messages`) in the same transaction, so a redelivery is skipped and a rolled-back attempt is retried.
  - In the .NET services the inbox is MassTransit's `InboxState` row, and on PostgreSQL its concurrency token is the `xmin` system column (added 2026-11-30). MassTransit maps a `RowVersion` that only SQL Server changes; here it stayed NULL, so a redelivery that overlapped the first delivery went unnoticed and both ran the consumer (about one run in ten of the shipment outbox test). With `xmin` the stale copy fails, is retried and finds the message handled.
- **Outbox:** outgoing events are rows written in the same transaction as the state change. A relay publishes committed rows, waits for the broker confirm, then marks them; the row id is the message id so consumers can dedupe. Never publish to the broker inside or after the business transaction.
- **The database enforces invariants too:** CHECK constraints, unique indexes. Add constraints `NOT VALID` so a legacy row cannot make startup fail and the container restart-loop.
- **Money and quantities are decimals end to end** (`BigDecimal`, `decimal`, `NUMERIC`), never `double`.
- **No network calls inside a transaction** (prices, other services): fetch first, then open the transaction.

### 4. Test-first

- Domain rules are written test-first: a failing unit test, then the code. These tests use no database and run in milliseconds.
- Transaction guarantees are proven against a real database with Testcontainers: concurrent writers cannot break the invariant, state and outbox commit or roll back together, constraints reject bad data, the relay publishes each row once. These tests skip (not fail) when Docker is missing.
- The end-to-end smoke (`deploy/scripts/test-smoke.ps1`) must still pass.

## Rollout

| Service | Invariants worth an aggregate | Work |
|---|---|---|
| [wallet](../kilavuz/wallet.md#tasarım-ilkeleri) (Java) | balance, charge/refund once, assets only for paid orders | Done: domain model, ports, outbox, CHECKs, Testcontainers |
| [inventory](../kilavuz/inventory.md#tasarım-ilkeleri) (Java) | stock never oversold, reservation closed once | Done: StockItem/Reservation, outbox, CHECKs, Testcontainers |
| [order](../kilavuz/order.md#tasarım-ilkeleri) (Node) | saga transitions, compensation | Done: Order aggregate on the transition functions; outbox/inbox already existed |
| [catalog](../kilavuz/catalog.md#tasarım-ilkeleri) (.NET) | price moves once per completed order or desk sale | Done: behaviour in `ChemicalElement`, one `TradeMarker` per trade, row locks, MassTransit EF Core outbox + inbox (its old reservation consumers were never registered and were removed; stock belongs to inventory) |
| [shipment](../kilavuz/shipment.md#tasarım-ilkeleri), [notification](../kilavuz/notification.md#tasarım-ilkeleri) (.NET) | shipment decided once; no event lost between broker and service | Done: `OrderShipment.Open` + EF outbox/inbox; notification has no DB, webhooks carry X-Element-Delivery for dedupe |
| [identity](../kilavuz/identity.md#tasarım-ilkeleri) (.NET) | API key and webhook limits, revocation, one open session per refresh token | Done: rules in `ApiKey`, `WebhookSubscription`, `UserSession`. Since ADR 0006 it publishes `UserDeletedEvent` through the MassTransit EF Core outbox; it consumes nothing, so it has no inbox |
| [compound](../kilavuz/compound.md#tasarım-ilkeleri), [science](../kilavuz/science.md#tasarım-ilkeleri), [gateway](../kilavuz/gateway.md#tasarım-ilkeleri) | no state that changes, so no aggregate | Done: rules in value types, folder direction guarded by an architecture test |

## Consequences

- More files per service (domain, ports, adapters), in exchange for rules that live in one place and are tested without infrastructure.
- Events are delivered at least once and slightly later (relay poll, default 500 ms); every consumer must stay idempotent.
- The outbox and inbox tables grow; both are pruned at startup (outbox: published rows older than 7 days).
- Every stateful service waits for Postgres at startup (shared-lib `IsTransientStartupError`, order-service `DatabaseOutages`) instead of crash-looping while it boots.
- order-service also stays up when Postgres or RabbitMQ goes away later (2026-12-23; before, it exited and let Docker restart it, and its port refused connections for the whole outage). It answers 503 for what needs the database, keeps saga messages unacknowledged without counting an attempt, and reconnects to the broker in the process. Without a broker it still accepts orders: order and events are one transaction, and nothing is charged before the saga runs.
- Testcontainers is pinned to 1.21.4 in Java services because Spring Boot 3.4.1 ships 1.20.4, which Docker Engine 29 rejects. (Superseded 2026-11-14: the services run on Spring Boot 4.1, which manages Testcontainers 2; the pin is gone.)
