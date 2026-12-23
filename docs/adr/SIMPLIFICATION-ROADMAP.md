# Simplification roadmap (quarterly)

Horizon: through 2026-12-31.

| Goal | Action | Status |
|------|--------|--------|
| One merge gate | GitHub Actions path matrix (`.github/workflows/ci.yml`); the Jenkinsfile stays for a self-hosted controller | Changed 2026-11-28 (was: Jenkins only, no controller reported to GitHub; see [CI-GITHUB.md](../CI-GITHUB.md)) |
| Observability lean | Keep metrics red; correlation id only | Done (ADR 0001) |
| Polyglot freeze | Java wallet/inventory stay | Done (ADR 0002) |
| Auth storage | httpOnly cookies with a rotating refresh token | Done ([ADR 0009](./0009-web-session-in-httponly-cookies.md)) |
| Notification durability | Persistent retry + history | Deferred to P3 (see below) |
| Atlas photo gaps | Content backlog, not engineering | Product list |
| Monorepo UX | Root `test` / `lint` / `up` / `present` scripts | Done |

## Notification — P3 deferral (decision record)

Decision (2026-09-26): do not implement durable retry queues + delivery history this quarter.

- Current: the event itself is not lost. The broker hands it over at least once, and it is acknowledged only when every hook was tried. The hook side is best effort: `order.updated` gets two attempts 10 s apart, `price.updated` one ([ADR 0005](./0005-price-events-stream-and-webhooks.md)); failures are logged
- Ceiling: a receiver that is down for longer than those attempts misses the event, which is acceptable for demo webhooks. (Corrected 2026-12-23: this said at-most-once.)
- Upgrade path (P3): outbox table in notification DB + admin list of deliveries

## Atlas photo gaps (product, not tech)

~75/118 element photos; intentional nulls for gases / synthesis / weak Commons matches. Do not fill them with badly licensed images. The content backlog lives with the editorial/media inventory, not in a CI or service ticket.
