# ADR: DDD, TDD, SOLID and ACID in every service, where each pattern protects something

- **Status:** Accepted
- **Date:** 2026-12-23
- **Sharpens:** [ADR 0003](./0003-service-layering-outbox-tdd.md). Its layers, transaction rules and test order stay. This record says how far they go, what replaces them in a service without state, and how a claim is proven.
- **Context:** ADR 0003 made wallet-service the reference and listed which services needed an aggregate. The other services followed it unevenly: rules still sat in controllers and SQL, layers were kept by habit and not by a check, tests existed that no broken rule could turn red, and several services were called "nothing to do". The owner asked for DDD, TDD, SOLID, OOP and ACID in their best current form in every service, and for each service to be described in detail.

## Decision

**A pattern goes in when it protects a rule, removes real duplication, or makes a rule testable without infrastructure.** Otherwise it stays out, and the service's page says why. A service without a changing state gets value types and tests, not an empty aggregate.

- **DDD.** One bounded context per service with its own words. An aggregate owns its invariants: no public setter, creation through a factory, methods that say what happened. Values with a rule or a unit (money, grams, a symbol, a key hash, a chemical formula) are types that cannot hold an invalid value. Domain types do not leave the service; integration events in `shared-lib/Events` are a separate, stable contract.
- **SOLID and OOP.** A controller or listener translates and calls one use case. Closed sets are closed types, not strings compared in several places. An interface exists only for something outside the process (database, broker, HTTP, clock), next to the use case that needs it. No interface with a single implementation and no test double.
- **ACID.** One use case is one local transaction with a visible boundary and no network call inside. Check-then-act needs a row lock, a unique index or a version. The database repeats the invariants (`CHECK`, `UNIQUE`, foreign keys), added so that existing data cannot stop a start. Across services: outbox, inbox or an idempotent consumer, and compensation.
- **TDD.** A change starts with a test that fails for the right reason. Most tests need no infrastructure; locks, constraints and the outbox are tested on real PostgreSQL and RabbitMQ.
- **Two checks keep it true.** Every service has an architecture test that fails when a rule imports a framework, or a controller reaches the database. And a rule counts as tested only if breaking it on purpose turns a test red.
- **Each service explains itself** in the section "Tasarım ilkeleri" of its page in [docs/kilavuz](../kilavuz/README.md): context, invariants and where each is enforced, ports, transactions, what happens after a crash, tests and known limits.

| Service | What it protects | Aggregate | Instead, where there is none |
|---|---|---|---|
| [identity](../kilavuz/identity.md#tasarım-ilkeleri) | who may enter | `UserSession`, `ApiKey`, `WebhookSubscription`, `AccountErasure`, `LearningProgress` | |
| [wallet](../kilavuz/wallet.md#tasarım-ilkeleri) | the balance and the ledger | `Wallet` | |
| [inventory](../kilavuz/inventory.md#tasarım-ilkeleri) | stock is never sold twice | `StockItem` with its `Reservation` | |
| [order](../kilavuz/order.md#tasarım-ilkeleri) | the steps of a purchase | `Order` | |
| [catalog](../kilavuz/catalog.md#tasarım-ilkeleri) | one trade moves the price once | `ChemicalElement` | |
| [shipment](../kilavuz/shipment.md#tasarım-ilkeleri) | one decision per order | `OrderShipment` | |
| [notification](../kilavuz/notification.md#tasarım-ilkeleri) | where a webhook may go | | value types, delivery guarantees |
| [compound](../kilavuz/compound.md#tasarım-ilkeleri) | valid products | | immutable products, checked when built |
| [science](../kilavuz/science.md#tasarım-ilkeleri) | valid queries, conserved atoms | | immutable catalogue, closed value types |
| [gateway](../kilavuz/gateway.md#tasarım-ilkeleri) | nobody passes in doubt | | closed set of outcomes, atomic Redis commands |

Options not taken:

- *The same folder layout and the same building blocks everywhere.* Easy to check, but it fills read-only services with repositories and handlers that decide nothing.
- *A framework for it (mediator, CQRS bus, event sourcing).* Each use case has one caller and one handler. A bus would hide that and test nothing new.
- *Coverage as the measure.* A line can be covered by a test that does not notice when the rule is gone. Coverage stays a floor in order-service; the measure is a broken rule that turns a test red.
- *An architecture library per language.* The check is small: a reflection or import scan with no new dependency.

## Consequences

- More types, and rules that can be read without a database or a framework in the way.
- Existing databases are upgraded in place. New `CHECK` constraints are `NOT VALID`, so old rows are not scanned; a unique index that old data violates is skipped with a warning in the log.
- No public contract changed for it: routes, JSON, event names, queue names and settings stayed. The few places that became stricter are listed in the [API changelog](../API-CHANGELOG.md) and the [deploy checklist](../DEPLOY-CHECKLIST.md).
- The integration suite is slower than before, because locks and constraints are tested against real databases.
- A new service starts from this record. If it has nothing to protect, its page says so in one sentence.
