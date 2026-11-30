# ADR: The web session lives in two httpOnly cookies, and the gateway checks the access token itself

- **Status:** Accepted
- **Date:** 2026-11-30
- **Context:** The web app kept a two-hour JWT and an API key it minted for itself (`Web Dashboard Key`) in `localStorage`. Any script running on the origin could read both and use them from anywhere until they ran out or were revoked ([AUTH-XSS.md](../runbooks/AUTH-XSS.md), finding 8 of the service review). The gateway did not look at the JWT at all: protected routes took only `X-API-Key`, and identity-service checked the JWT for its own routes. [AUTH-COOKIE-BACKLOG.md](../runbooks/AUTH-COOKIE-BACKLOG.md) set the exit criteria.

## Decision

- **Two cookies, set by identity-service at sign-in, readable by no script.**
  - `element_session`: the access token, an HS256 JWT that lives 15 minutes (`JwtSettings:ExpiryMinutes`) and now carries a `session_id` claim. `Path=/api/v1`.
  - `element_refresh`: an opaque refresh token (`ele_rt_` and 43 random base64url characters). Only its SHA-256 is stored. `Path=/api/v1/auth/session`, so it travels only to the two session endpoints.
  - Both are `HttpOnly`, `SameSite=Strict`, and `Secure` when `PUBLIC_WEB_ORIGIN` is https.
- **A session is a row in `UserSessions`** (identity database), one per signed-in browser. It is renewed by `POST /api/v1/auth/session/refresh`, which rotates the refresh token every time. The token it replaced still works for 10 seconds and then only returns a new access cookie: two tabs renewing at once, or an answer lost on the way, do not sign the user out. Presenting a replaced token later ends the session (reuse detection). A session ends after 14 days without use and after 90 days in any case (`Session:IdleDays`, `Session:LongestDays`); an account keeps at most 20 open sessions.
- **Ending a session reaches the gateway at once.** `POST /api/v1/auth/session/logout`, a password change or reset and account deletion delete the rows and write `session:<id> = ended` in Redis for the lifetime of an access token plus a margin, like the revoked mark of ADR 0007. identity-service also checks every Bearer token against an open session, so a token without `session_id` (any token issued before this change) is refused.
- **The gateway validates the access token itself**, with the same `JwtSettings:Secret` as identity-service, and refuses to start without it. On routes that need an API key it now accepts either `X-API-Key` (which wins when sent) or the access cookie, checks the Redis mark, and counts the account's requests at 10 per second. On identity routes marked `ForwardSession` it hands the cookie on as `Authorization: Bearer`. The `Cookie` header is removed before any other service sees the request.
- **CSRF: `SameSite=Strict` plus an origin check.** `CrossOriginGuardMiddleware` refuses (403) any request other than GET, HEAD and OPTIONS when `Sec-Fetch-Site` says another site, or when `Origin` is not one of the CORS origins, and also when a session cookie arrives with neither header. Scripts and servers that send an API key and no cookie are not affected. This follows the OWASP CSRF cheat sheet: Fetch Metadata first, origin verification as the fallback.
- **The web app keeps no credential.** `localStorage` holds only a note (`elementapi:session`: user id and two expiry times) so the page can draw itself and tabs hear of a sign-in or sign-out. Every request goes with `credentials: "include"`; `webSession.ts` renews 10 seconds before the access token runs out and once after a 401, one renewal per tab and one across tabs (Web Locks). The old `token` and `apiKey` keys are removed on every page load. The site no longer mints `Web Dashboard Key`s; leftover ones are marked on the account page so the user can revoke them.

Options not taken:

- *A backend-for-frontend that holds the tokens* (RFC 10017, BCP 212, section 6.1). It keeps tokens out of the browser altogether, but adds a stateful service between the web app and the gateway. The gateway already sits on the same origin, so the cookies give the same property ("no token a script can read") without a new service.
- *Access token in memory, refresh token in a cookie.* A script could still read the access token from memory while the page is open, and every reload would need a refresh first.
- *An asymmetric key with a JWKS endpoint.* It lets the gateway verify without being able to issue. With two services owned by one team and one secret already in every deploy, it added key rotation work for no gain today. Worth revisiting if a third party verifies tokens.
- *The `__Host-` cookie prefix.* It requires `Path=/` and `Secure`; path scoping keeps the refresh cookie away from every other route, and local stacks run on plain http.
- *A CSRF token.* With `SameSite=Strict`, Fetch Metadata and the origin check, a token adds a round trip and state for no case the three miss in the browsers the build targets.

## Consequences

- **httpOnly stops token theft, not XSS.** A script injected into the page can still act as the user while the page is open, including creating an API key that outlives the session. CSP and escaping remain the defence against that ([AUTH-XSS.md](../runbooks/AUTH-XSS.md)).
- Every session in the browser ends with the deploy: tokens issued before it have no `session_id`, so users sign in once more. identity-service and the gateway go out together, with the same `JWT_SECRET` (`docs/DEPLOY-CHECKLIST.md`).
- `POST /api/v1/auth/login` still returns `token` in the body for scripts; it now lives 15 minutes. Scripts that kept a two-hour token should use an API key.
- `Authorization: Bearer` is not accepted on wallet, order and desk routes; those take an API key or the cookie.
- A refresh answer lost for more than 10 seconds, or a browser that restores an old cookie jar, ends the session: the user signs in again. That is the price of reuse detection.
- Requests signed in by cookie share one 10-per-second budget per account, whatever key quotas the account has.
- The session endpoints use the public rate-limit bucket, not the sign-in one, so renewals of many tabs do not lock anyone out.
