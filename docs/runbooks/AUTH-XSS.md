# Auth XSS runbook — cookie session

## Risk

Since [ADR 0009](../adr/0009-web-session-in-httponly-cookies.md) the web session is two httpOnly cookies (`element_session`, `element_refresh`) that no script can read. `localStorage` holds only `elementapi:session`: the user id and two expiry times, which give nobody access.

What an XSS on the origin can still do: **act as the signed-in user while the page is open.** It can call any endpoint the page can, with the user's cookies, including `POST /api/v1/api-keys/generate`. An API key created that way outlives the session and works from anywhere. httpOnly stops token theft, not that.

## Detection

- API keys the user did not create (account page, "API anahtarları"), or a key used from an unknown IP
- Unexpected API usage (orders, desk sales) for a user who is idle
- An identity-service warning that a replaced refresh token was presented again: either a lost answer or a copied cookie jar
- CSP / browser console violations after a deploy

## Immediate response

1. **Contain one user:** a password change or reset ends every session of the account at once (rows deleted, Redis `session:<id>` marks written for the gateway). Revoke the API keys the user did not create; revocation reaches the gateway at once (ADR 0007).
2. **Contain everyone:** rotate `JWT_SECRET` on identity-service **and** the gateway together. Every access token stops working; browsers renew with their refresh cookie, so to end those sessions too, delete the rows: `DELETE FROM "UserSessions";` in the identity database.
3. **Patch the XSS:** find the injection (unsanitized HTML, markdown, open redirects). Prefer React escaping; avoid `dangerouslySetInnerHTML` on user input.
4. **CSP:** production Caddy sends a strict CSP (see `deploy/Caddyfile.elements-api`). Confirm the headers on `https://…`.
5. **Postmortem:** note the vector, the time window and which keys were created or used; revoke them.

## Hardening in place

- httpOnly, `SameSite=Strict`, `Secure` session cookies; access token 15 minutes; refresh rotation with reuse detection
- The gateway refuses state-changing requests from other sites (`CrossOriginGuardMiddleware`)
- Caddy: `X-Content-Type-Options`, `X-Frame-Options DENY`, `Referrer-Policy`, `Permissions-Policy`, CSP (see Caddyfile)
- Gateway rate limits on auth; optional Turnstile on register and login
