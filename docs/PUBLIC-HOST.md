# Public host — elements-api.ahmetfuzunkaya.com

One compose path brings up infra, services, web-app and Caddy. Browser and API share one origin (`VITE_API_BASE_URL=/api/v1`). Caddy splits the traffic; web nginx does not proxy `/api`.

## Standalone science API

For a free, read-only atlas, run just the science container. It serves the site,
the guest lab, `/docs`, `/openapi.json` and the v2 API. It needs no account
service, database, broker or v1 keys. Use this profile on a separate host or
hostname if the full platform already serves traffic.

1. Pick the real public HTTPS origin and point its DNS to your host. Substitute
   that origin for `https://atlas.example.org` in the commands below.
2. Build on the host. Compose binds the service to loopback. The public URL
   is baked into the web metadata, so rebuild after a hostname change.

```sh
export VITE_PUBLIC_SITE_URL=https://atlas.example.org
docker compose -f docker-compose.science.yml up -d --build
curl -fsS http://127.0.0.1:5080/health/ready
SCIENCE_API_BASE=http://127.0.0.1:5080 node deploy/scripts/test-scientific-api.mjs
```

3. Route the whole hostname to `127.0.0.1:5080` through the host's HTTPS
   reverse proxy. For host Caddy, a dedicated site block looks like this.

```caddyfile
atlas.example.org {
    reverse_proxy 127.0.0.1:5080
}
```

4. Check the public origin after DNS and TLS are ready. Verify that the profile
   in the test report is `science-service alone`. Open `/docs` in a browser and try
   a search without signing in. Confirm the canonical URL in the page head.

```sh
curl -fsS "$VITE_PUBLIC_SITE_URL/openapi.json"
curl -fsS "$VITE_PUBLIC_SITE_URL/api/v2/coverage"
SCIENCE_API_BASE="$VITE_PUBLIC_SITE_URL" node deploy/scripts/test-scientific-api.mjs
```

Monitor readiness and a small projection such as `/api/v2/elements/fe?fields=symbol`.
Check for sustained 429s and 5xx responses in the proxy logs. Keep the last
working image or revision for rollback. Use the same build command at that
revision to restore the previous snapshot and site together.

The remaining sections describe the full platform with accounts and commerce.

## Environments (dev / test / prod)

| Env | Local URL | Compose project | ASP.NET / Node | Env file |
|---|---|---|---|---|
| Dev | http://localhost:8080 | `element-dev` | Development / development | `docker/.env.public.dev` |
| Test | http://localhost:8081 | `element-test` | Staging / production | `docker/.env.public.test` |
| Prod (local smoke) | http://localhost:8082 | `element-prod` | Production / production | `docker/.env.public.prod` |
| Prod (real server) | https://elements-api.ahmetfuzunkaya.com | `element-prod` | Production / production | same file; set `CADDY_SITE`, ports `80`/`443` and `https://` origins |

Side-by-side local stacks use different `ELEMENT_ENV` container name prefixes and host ports so they do not collide. Real Let's Encrypt needs DNS A/AAAA on the server and `CADDY_SITE=elements-api.ahmetfuzunkaya.com`.

## Path map

| Public path | Target | Notes |
|---|---|---|
| `/`, `/lab`, `/element/*`, `/compound/*`, … | web-app | SPA `try_files` falls back to `index.html` |
| `/media/atlas/*`, `/assets/*`, `og.jpg` | web-app | Static; science JSON uses root-relative `/media/…` |
| `/api/v1/**` | gateway | Auth, market, orders, shipments track |
| `/api/v2/**` | gateway, routed to science-service | Public scientific API, open to every origin |
| `/swagger/**` | gateway, routed to catalog | OpenAPI UI (product docs stay at `/docs`) |
| `/health` (HTML host) | web nginx | Gateway `/health` is internal only |
| `/metrics`, `/health-ui` | — | Gone; expect 404 |

Internal only (no host ports; public overlay `ports: !override []`): postgres, redis, rabbitmq, identity, catalog, compound, science, order, wallet, inventory, shipment, notification, gateway, web-app. Do not publish those on a public server. Public ports: Caddy `CADDY_HTTP_PORT` / `CADDY_HTTPS_PORT` only.

Abuse protection at the edge: Caddy security headers (nosniff, frame deny, referrer, permissions, production CSP for SPA + Turnstile + Google Fonts) and `request_body` 1MB. A client that stalls is dropped (10 s for the headers, 30 s without progress on an answer), and a connection holds at most about 400 KB: `docker-compose.public.yml` limits the socket buffers of the `caddy` container and its memory (`CADDY_MEM_LIMIT`, 512m). Measured over TLS: 700 clients that never read a 1.6 MB answer take 297 MB, 12,000 unfinished headers 396 MB, and other visitors are served meanwhile. About 1,000 such answers at once still fill 512 MB; Caddy then restarts. That takes at least six addresses, because the gateway gives each one 60 requests per 10 seconds. Against more, use Cloudflare (below). Stock Caddy has no `rate_limit` plugin, so the gateway enforces the limits: register and mail requests 5/min, other auth POST 15/min, everything else 60/10s. The public wallet welcome grant defaults to 1000 (`WALLET_WELCOME_GRANT`).

### Captcha (Cloudflare Turnstile)

Controlled by env. With empty keys, captcha is off (local/dev still works).

| Key | Where | Role |
|---|---|---|
| `CAPTCHA_SECRET_KEY` | identity (compose env) | Server siteverify; when set, register + login require a token |
| `VITE_CAPTCHA_SITE_KEY` | web-app build arg | Widget on `/login` + `/register`; rebuild web after change |

`GET /api/v1/auth/capabilities` includes `captcha: true|false`. A missing or invalid token returns a clear Turkish error.

Create a widget in the [Cloudflare Turnstile dashboard](https://dash.cloudflare.com/?to=/:account/turnstile), paste both keys into `docker/.env.public.prod`, then rebuild identity + web (or full public stack).

### Optional Cloudflare proxy (real WAF)

After DNS A/AAAA points here, you can orange-cloud the hostname in Cloudflare DNS. This puts Cloudflare's WAF/DDoS protection in front of Caddy. The stack works without it. Do not switch it on as-is: every visitor would share one rate-limit bucket. Cloudflare's ranges (<https://www.cloudflare.com/ips/>) must first go into **two** places, the same list in both:

1. `deploy/Caddyfile.elements-api`, as one more line in the `servers` block that is already at the top of the file (Caddy accepts only one global block). Without it Caddy throws away the visitor address Cloudflare reports and sends the gateway Cloudflare's own.

   ```caddy
   {
   	servers {
   		trusted_proxies static <Cloudflare range> <Cloudflare range> …
   		timeouts {
   			…
   		}
   	}
   }
   ```

2. `TRUSTED_PROXY_CIDRS` in the env file, **in addition to** the private ranges that are already there. The gateway walks `visitor, Cloudflare` from the right and stops at the first address that is not a trusted proxy: without the private ranges that is Caddy, without Cloudflare's it is Cloudflare.

   ```bash
   TRUSTED_PROXY_CIDRS=10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,<Cloudflare range>,<Cloudflare range>,…
   ```

Restart `caddy` (its file is mounted) and recreate `gateway-service` (`up -d`) afterwards. A visitor cannot use this to pick an address: whatever they put into `X-Forwarded-For` stands left of the address Cloudflare adds, and a request that does not come through Cloudflare still counts under its own address. This was run with Caddy 2.9 and the gateway, with a stand-in for Cloudflare: with either setting missing, 60 requests of one visitor locked out the next one; with both, only that visitor.

ACME still needs port 80 reachable (HTTP-01); the alternative is Cloudflare Full (strict) + an origin cert later. The default path here is direct Let's Encrypt on Caddy.

## 1. Env

```bash
cp docker/.env.public.dev.example  docker/.env.public.dev
cp docker/.env.public.test.example docker/.env.public.test
cp docker/.env.public.prod.example docker/.env.public.prod
```

Replace every `replace-with-…` placeholder (especially Prod). Generate secrets:

```bash
openssl rand -hex 32   # JWT_SECRET
openssl rand -hex 32   # INTERNAL_API_KEY
openssl rand -hex 32   # POSTGRES_PASSWORD / RABBITMQ_DEFAULT_PASS
openssl rand -hex 32   # once for each of the seven DB_PASSWORD_* keys (IDENTITY, CATALOG, COMPOUND, ORDER, WALLET, INVENTORY, SHIPMENT)
```

Each service logs in to Postgres as its own role with its own password (`DB_PASSWORD_*`) and can open only its own database; `docker/init-scripts/init.sh` creates the roles on the first start of an empty data volume. `POSTGRES_PASSWORD` is the superuser, kept for that first start, for backups and for you. A volume created before the roles existed has none of them: start from an empty one (`down -v`). `server-up.sh` and `fill-public-prod-env.ps1` generate all of these.

`JWT_SECRET` and `INTERNAL_API_KEY` must be ≥32 characters, must not contain `ChangeMe`, and must not be `element-internal-dev-key`. Rebuild web-app after changing any `VITE_*` (including `VITE_CAPTCHA_SITE_KEY`).

Leave `SMTP_*` empty for the e-postasız beta (password recovery stays off and `GET /auth/capabilities` reports it). Optional Resend later: see [LOCAL-VERIFICATION.md](./LOCAL-VERIFICATION.md#resend-kararı).

Leave `CAPTCHA_SECRET_KEY` / `VITE_CAPTCHA_SITE_KEY` empty until you want Turnstile on register/login (see Captcha section above).

`TRUSTED_PROXY_CIDRS` defaults to Docker private ranges in public examples so gateway `ClientIp` / rate limit trust Caddy's `X-Forwarded-For`. Empty trusts every private network. A value that is not a list of CIDRs stops the gateway at startup.

### Linux server: one command

A fresh Ubuntu/Debian VPS needs only Docker; no PowerShell, .NET, Node or Java on the host.

```bash
curl -fsSL https://get.docker.com | sh
git clone <repo-url> element-api && cd element-api
./deploy/scripts/server-up.sh elements-api.ahmetfuzunkaya.com
```

The first run writes `docker/.env.public.prod` with fresh secrets (copy that file somewhere safe: it is the only place they exist). Every run refuses placeholder secrets, builds the images one at a time (the default parallel build exhausts a small VPS) and returns only when every container is healthy. To redeploy: `git pull && ./deploy/scripts/server-up.sh`.

Size: the stack idles at about 1.2 GB of RAM, measured with `docker stats` in Production mode before science-service became its own container. A 4 GB / 2 vCPU VPS runs it; the image build is the heavy part, which is why the script builds one image at a time. Expect the first build to take 20 to 40 minutes on a small machine.

After it returns, check the public edge from any machine (read-only, creates no account):

```bash
node deploy/scripts/test-public.mjs https://elements-api.ahmetfuzunkaya.com --rate-limit
```

Before running it:

- DNS: an A record for the hostname must point at the server, and ports 80/443 must be open, or Caddy cannot obtain a certificate. Add an AAAA record only if the Docker daemon has IPv6 enabled; otherwise Docker's userland proxy can hand IPv6 connections to Caddy with the bridge gateway as their source address, and every IPv6 visitor then shares one rate-limit bucket.
- Backups: the stack does not back itself up. One cron line on the host is enough for this data volume:

```bash
# /etc/cron.d/element-backup — nightly dump, keep 14 days
0 3 * * * root docker exec element-prod-postgres pg_dumpall -U postgres | gzip > /var/backups/element-$(date +\%F).sql.gz && find /var/backups -name 'element-*.sql.gz' -mtime +14 -delete
```

Restore rehearsal: `node deploy/scripts/test-backup-restore.mjs`.

- Stock: nothing else replenishes the simulated stock except customers selling back, so inventory-service tops every element that fell below the starting 100 000 g back up every Monday at 04:00 UTC (it only ever raises stock, so the "reserved ≤ stock" constraint holds). Change the schedule with `STOCK_RESTOCK_CRON` in the env file (Spring cron, six fields); `-` switches it off.

### Real server Prod checklist (PowerShell path)

Same result as `server-up.sh`, for hosts that have PowerShell. Do this on the host after DNS points here (do not invent another domain):

1. DNS: point A (and AAAA if any) for `elements-api.ahmetfuzunkaya.com` at this server.
2. Env: set these in `docker/.env.public.prod`:

```bash
CADDY_SITE=elements-api.ahmetfuzunkaya.com
CADDY_HTTP_PORT=80
CADDY_HTTPS_PORT=443
PUBLIC_WEB_ORIGIN=https://elements-api.ahmetfuzunkaya.com
VITE_PUBLIC_SITE_URL=https://elements-api.ahmetfuzunkaya.com
PUBLIC_API_BASE=https://elements-api.ahmetfuzunkaya.com
# paste openssl rand -hex 32 values for JWT / INTERNAL_API_KEY / DB / Rabbit
```

3. Ports: open 80/443 to the world (firewall / cloud SG).
4. Start: `./deploy/scripts/present-public.ps1 -Server`  
   The script stops with a clear error if `CADDY_SITE` is missing or still `http://:80`, the ports aren't 80/443, or the secrets still look like placeholders.
5. Verify: `curl -sI https://elements-api.ahmetfuzunkaya.com/ | head -n1`

## 2. Compose

One env:

```powershell
./deploy/scripts/present-public.ps1 -Environment Dev
# Test | Prod
```

All three local (ports 8080 / 8081 / 8082):

```powershell
./deploy/scripts/present-public.ps1 -All
```

Manual equivalent:

```bash
docker compose -p element-dev --env-file docker/.env.public.dev \
  -f docker-compose.yml -f docker-compose.public.yml up -d --build
```

Caddyfile: `deploy/Caddyfile.elements-api` (`{$CADDY_SITE}`). Compose refuses an empty `CADDY_SITE`. To stop: `./deploy/scripts/stop-local.ps1 -Public` (or `-Environment Dev`).

### Optional: TLS on the host instead

If you prefer host Caddy and loopback binds, use `deploy/Caddyfile.elements-api.example` with `docker-compose.yml` alone. That file binds every port, the gateway (5000) and the web app (6241) included, to `127.0.0.1`, so only a program on the host can reach them. It also carries the development defaults for passwords: set every secret first. The default is Caddy inside compose.

## Verify

Local:

```bash
curl -sI http://localhost:8080/ | head -n1
curl -s http://localhost:8080/api/v2/elements/fe | head -c 200
curl -sI http://localhost:8081/ | head -n1
curl -sI http://localhost:8082/ | head -n1
```

Server:

```bash
curl -sI https://elements-api.ahmetfuzunkaya.com/ | head -n1
curl -s https://elements-api.ahmetfuzunkaya.com/api/v2/elements/fe | head -c 200
```

Matrix self-check: `node deploy/tests/public-env-matrix.test.mjs`

The web session lives in two httpOnly, `SameSite=Strict` cookies (same origin, `Secure` on https); nothing secret is kept in `localStorage` (ADR 0009). The gateway and identity-service need the same `JWT_SECRET`. Gateway rate limiting trusts `X-Forwarded-For` from loopback or `TRUSTED_PROXY_CIDRS` / RFC1918 peers (in-compose Caddy).
