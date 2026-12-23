# Solo maintenance — rarely touched services

These services should change rarely. Prefer env/docs fixes over code changes.

| Service | Why rare | Touch when |
|---------|----------|------------|
| `shipment-service` | Demo carrier only | Saga contract / tracking format |
| `notification-service` | Webhook fanout only | SSRF allowlist / event names |
| `compound-service` | Read-only shop products | Product list (`compounds.json`) |
| `wallet-service` | Java ledger | Credit limit / welcome grant / debit bugs |
| `inventory-service` | Java stock | Default grams / reserve bugs |
| `shared-lib` | Cross-cutting | Event contract / prod config guards |

Frequently changed (hot paths): `web-app`, `gateway-service`, `identity-service`, `order-service`, `catalog-service` (pricing), `science-service` (the public v2 API, [ADR 0010](./0010-science-service-owns-v2.md)).

Quarterly simplification target: see [SIMPLIFICATION-ROADMAP.md](./SIMPLIFICATION-ROADMAP.md).
