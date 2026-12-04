# Deploy checklist — public / prod

Check these before you point DNS at a host. Full domain/TLS walkthrough: [PUBLIC-HOST.md](./PUBLIC-HOST.md). Env fill procedure: [ops/PROD-ENV.md](./ops/PROD-ENV.md).

## Ports (must hold)

Public overlay (`docker-compose.public.yml`) sets `ports: !override []` on every app and infra service. Only Caddy publishes host ports:

| Host | Service |
|------|---------|
| `CADDY_HTTP_PORT` (prod: 80) | Caddy, proxying to web + gateway |
| `CADDY_HTTPS_PORT` (prod: 443 + UDP) | Caddy TLS |

Closed on the host (do not re-publish): postgres, redis, rabbitmq, identity, catalog, compound, order, wallet, inventory, shipment, notification, and also gateway and web-app.

Verify after `present-public.ps1 -Server`:

```powershell
docker compose -p element-prod --env-file docker/.env.public.prod `
  -f docker-compose.yml -f docker-compose.public.yml ps
# Expect: only caddy maps 0.0.0.0:80 / :443
```

If a service shows `0.0.0.0:5000` (or any app port), stop and fix the overlay. The gateway must stay internal.

## Secrets

- [x] Generator: `deploy/scripts/fill-public-prod-env.ps1` (gitignored `docker/.env.public.prod`)
- [ ] On the deploy host: confirm `JWT_SECRET` is ≥32, not `ChangeMe*` and not the example placeholder
- [ ] On the deploy host: confirm `INTERNAL_API_KEY` is ≥32 and not `element-internal-dev-key`
- [ ] Postgres / Rabbit passwords are unique (the script generates them; copy the file to the host securely)
- [ ] `present-public.ps1 -Server` passes (rejects weak secrets)

These processes exit in prod when `INTERNAL_API_KEY` is weak: order-service (`NODE_ENV=production`), .NET services (`ValidateProductionConfiguration`), wallet-service (`ProductionSecretsGuard`). See [ops/INTERNAL-API-KEY.md](./ops/INTERNAL-API-KEY.md).

## One-time: RabbitMQ 3.13 to 4.4

- [ ] First deploy that includes the RabbitMQ 4.4 image: follow [runbooks/RABBITMQ-4.md](./runbooks/RABBITMQ-4.md). Check that the queues are empty before running `server-up.sh`; the broker starts empty on a new volume.

## One-time: account deletion reaches every service

- [ ] First deploy that includes `UserDeletedEvent` ([adr/0006](./adr/0006-account-deletion-reaches-every-service.md)): deploy the whole stack in one go, so wallet, order and shipment are bound to the event before identity publishes one. identity-service now reads `RabbitMQ__*` from compose and applies one additive migration (`AccountErasures` plus the MassTransit outbox tables).
- [ ] Afterwards `rabbitmqctl list_queues name messages consumers` shows `shipment-user-deleted` with a consumer, and `rabbitmqctl list_bindings | grep UserDeletedEvent` lists `wallet-service`, `order-service-saga` and `shipment-user-deleted`.
- [ ] Accounts deleted before this deploy were never announced. Their wallet, order and shipment rows stay until someone removes them by hand.

## One-time: the gateway remembers API keys

- [ ] First deploy that includes the API-key cache ([adr/0007](./adr/0007-api-key-cache-with-revoked-mark.md)): identity-service reads `RedisConnection` from compose and must reach the gateway's Redis. Deploy identity-service with or before the gateway. A new gateway in front of an old identity-service remembers keys that nobody marks, so a revoked key works for up to 30 more seconds.
- [ ] Afterwards revoke a test key and send one more request with it: the answer is 401. A warning `Could not mark ... revoked API keys in Redis` in the identity-service log means it cannot reach Redis.

## One-time: the web session moves to httpOnly cookies

- [ ] First deploy that includes the cookie session ([adr/0009](./adr/0009-web-session-in-httponly-cookies.md)): the gateway now validates the access token itself and refuses to start without `JwtSettings__Secret`. Both compose files pass `JWT_SECRET` to identity-service **and** the gateway; they must hold the same value. Deploy identity-service and the gateway together. identity-service applies one additive migration (`UserSessions`).
- [ ] Every user is signed out once: tokens issued before this deploy carry no session and are refused.
- [ ] `PUBLIC_WEB_ORIGIN` must be the https origin of the site: it sets the cookies' `Secure` flag and is one of the origins the gateway trusts for state-changing requests.
- [ ] Afterwards sign in on the site, check in the browser's developer tools that `element_session` and `element_refresh` are `HttpOnly` and `Secure`, that `localStorage` holds no `token` or `apiKey`, and that signing out makes `GET /api/v1/me/wallet` answer 401.

## Captcha / SMTP / DNS

- [ ] Turnstile: [ops/TURNSTILE.md](./ops/TURNSTILE.md). Empty means off (OK for beta)
- [x] SMTP: [ops/SMTP.md](./ops/SMTP.md). E-postasız beta (leave empty)
- [ ] DNS/TLS: [ops/DNS-TLS.md](./ops/DNS-TLS.md). Still NXDOMAIN until the Hostinger A record points at the deploy host IP

## Smoke after DNS

```bash
curl.exe -sI https://elements-api.ahmetfuzunkaya.com/ | findstr /I "HTTP"
curl.exe -sI https://elements-api.ahmetfuzunkaya.com/api/v2/elements/fe | findstr /I "HTTP"
# Expect 200; /metrics and /health-ui may 404 (intentional)
```

## Monitoring

- [ ] Uptime monitor on `GET /api/v2/elements/fe` (site up).
- [ ] Second monitor on `GET /api/v1/status/messages`. It answers `503` while a message sits in a `*_failed` / `*_error` queue (a refund or stock release that failed every retry) or while the broker cannot be asked. Details: `docker compose exec notification-service curl -s localhost:8080/health/parked`.
