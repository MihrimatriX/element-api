# Backlog — httpOnly cookie / short-lived token + refresh

| Field | Value |
|-------|--------|
| Status | Done |
| Decision recorded | 2026-09-26 |
| Done | 2026-11-30, see [ADR 0009](../adr/0009-web-session-in-httponly-cookies.md) |
| Owner | solo maintainer |

## Decision (2026-09-26)

Keep JWT + API key in `localStorage` for the current demo/beta. Plan migration to:

1. Short-lived access token (memory or short cookie)
2. Refresh token in httpOnly + `Secure` + `SameSite=Lax|Strict` cookie
3. CSRF strategy if cookie auth is used for state-changing POSTs

## What was built

1. The access token lives 15 minutes in the httpOnly cookie `element_session` (`Path=/api/v1`).
2. The refresh token lives in the httpOnly cookie `element_refresh` (`Path=/api/v1/auth/session`), rotated on every renewal, with reuse detection. Both cookies are `SameSite=Strict` and `Secure` on https.
3. CSRF: `SameSite=Strict` plus the gateway's `CrossOriginGuardMiddleware` (Fetch Metadata, then `Origin`).

## Exit criteria

- [x] Identity issues refresh cookie; access token ≤15-30 min (15 min)
- [x] Web stops persisting long-lived JWT in `localStorage` (nothing but a user id and expiry times; old keys are removed)
- [x] Playwright auth smoke updated (`e2e-auth/account.spec.ts` mocks the cookie session and fails on any `Authorization` header)
- [x] Runbook updated; this backlog marked done
