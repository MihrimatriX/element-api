# ADR: The gateway remembers a validated API key for 30 seconds, and identity-service marks a revoked key at once

- **Status:** Accepted
- **Date:** 2026-11-30
- **Context:** Every request with an API key made the gateway call identity-service, which read PostgreSQL. That was a deliberate choice: with no cache, a revoked key stopped working on its next request. The price was that every order, wallet and desk request waited on identity-service, and that none of them worked while it restarted. Review finding 9 asked for a cache; this record says how the first property was kept.

## Decision

- **The gateway remembers a confirmed key in Redis for 30 seconds.** The entry is `apikey:<sha256 of the key>` with the owner and the rate limit. While it is there the gateway does not ask identity-service. The per-second quota is still counted on every request.
- **identity-service writes a revoked mark over the entry.** When a key is revoked, when a password is changed or reset (every key of the account), and when an account is deleted, identity-service sets the entry to `revoked` for 5 minutes, after its own commit. The gateway answers 401 to a marked key without asking.
- **The gateway only writes where nothing is stored** (`SET NX`). A validation that was under way while the key was revoked finds the mark and cannot put the key back.
- **Only confirmed keys are remembered.** An unknown key costs one lookup each time; the per-IP limit caps those.
- **Both services read one definition** of the key name, the values and the two lifetimes: `shared-lib/ApiKeys/ApiKeyCacheEntry.cs`.
- **Redis is the gateway's Redis, and identity-service treats it as optional.** A mark that cannot be written is logged and the revocation still succeeds.

A key's owner and rate limit never change after it is issued, and a revoked key cannot be switched back on. So "active" can only become "revoked", and a mark is never wrong.

Options not taken:

- *`HybridCache` with an in-process tier.* The usual answer since .NET 9, and it protects against a stampede. But identity-service cannot evict the memory of a gateway process, so every revocation would lag by the in-process lifetime. The gateway makes a Redis round trip per request anyway for the quota, so the second tier would save little.
- *Publish the revocation through identity-service's outbox and let the gateway consume it.* The mark would be written even if identity-service crashed right after its commit. It gives the gateway a broker connection and a consumer, and the revocation would wait for the outbox and the broker. The 30 second lifetime already bounds the same failure.
- *Serve an expired entry while identity-service is down.* It would ride out a longer outage, but it stretches the worst case for a lost mark from 30 seconds to however long the entry is kept.
- *A signed, self-validating key.* No lookup at all, but revocation still needs a list, and the key format would change for every client.

## Consequences

- A revoked key is refused on its next request, as before, as long as identity-service reaches Redis. If the mark is lost (Redis unreachable from identity-service, or a crash between the commit and the write) the key works for at most 30 more seconds.
- Requests with a key that was used in the last 30 seconds keep working while identity-service is restarting. A key that was not used in that time gets 503 until it is back, as before.
- identity-service is asked once per key per 30 seconds instead of once per request.
- Redis is now part of the authentication path: whoever can write to it can make a key valid for any account. It is reachable from the compose network and from the host's loopback only, like the databases.
- identity-service gets a `RedisConnection` setting. Deploy it with or before the gateway: a new gateway in front of an old identity-service remembers keys that nobody marks, so a revocation takes up to 30 seconds.
- ADR 0006 said the gateway asks about the key on every request, so a deleted account cannot start anything new. That still holds through the mark. In the lost-mark case the window is 30 seconds, which the second announcement of ADR 0006 covers (30 seconds, 7 minutes of saga and 10 minutes of waiting are well under its 30 minutes).
- An account deletion reads the account's active keys just before the delete. A key issued in the instant between that read and the delete is not marked and falls under the same 30 seconds. (No longer possible since 2026-12-23: issuing a key and deleting the account both lock the account row first, so the key is either there to be marked or is never issued.)
