# GitHub Actions CI (pull request gate)

Every pull request and every push to `main` runs [`.github/workflows/ci.yml`](../.github/workflows/ci.yml). It is the merge gate. The Jenkins pipeline in [CI-JENKINS.md](./CI-JENKINS.md) stays in the repository for a self-hosted controller and the nightly full suite; it is optional and does not block merges.

Decision (2026-11-28): the gate moved from Jenkins to GitHub Actions. The Jenkins gate needs a running controller with a Windows or Linux agent, and none was reporting to GitHub: pull request #4 merged with no check at all, and it removed files the web build and two images depend on. Actions needs no host and reports on the pull request itself.

## Merge gate

GitHub → Settings → Branches → protect `main` → **Require status checks to pass** → select **`CI result`**.

Require only `CI result`. The other jobs are skipped when their paths did not change, and a required check that never runs leaves a pull request waiting forever. `CI result` always runs and fails when any job that did run failed or was cancelled.

## Path → job matrix

[`.github/scripts/changed-paths.sh`](../.github/scripts/changed-paths.sh) reads the changed paths and switches the jobs on. The rules follow what a job reads, not only its own folder.

| Job | Runs when the change touches | What it runs |
|-----|------------------------------|--------------|
| `web-app` | `web-app/`, `docs/kilavuz/`, the two `scientific-*.json` files | `npm ci`, `npm run lint`, `npm test`, `npm run build` |
| `order-service` | `order-service/`, `shared-lib/` | `npm ci`, `npm run check`, `npm test`, `npm run build` |
| `.NET unit tests` | any .NET service (science-service included), `shared-lib/`, `deploy/tests/`, `web-app/public/openapi.json` | the four projects of `deploy/scripts/test-unit.ps1` |
| `wallet-service`, `inventory-service` | the service's own folder | `mvn -B -q test` (Testcontainers) |
| `Integration tests` | any .NET service except science-service, `shared-lib/`, `deploy/tests/`, `order-service/`, `wallet-service/`, `deploy/Caddyfile*` | checks the public layout (`node --test deploy/tests/*.test.mjs`), builds order-service, then `dotnet test` with `Category=Integration` on `Element.Services.IntegrationTests` and `Element.Compound.Tests` |
| `Playwright smoke` | anything the web build or science-service reads | `npm run test:e2e` against `dotnet run` of science-service |
| `image <service>` | the inputs of that service's Dockerfile | `docker compose build <service>`, the build `server-up.sh` runs; `image science-service` also starts the container and runs `test-scientific-api.mjs` against it |
| `CI result` | always | fails when a job above failed or was cancelled |

A change to `.github/`, `docker/` or a `docker-compose*.yml` file runs every job. A change that touches none of the paths above (the README, most of `docs/`) runs only `CI result`.

science-service has two images from one Dockerfile: `science-service` is the API behind the gateway, `science` is the standalone atlas with the web build inside.

The image jobs are the ones that catch a broken deploy: the web-app and science images copy `docs/kilavuz/` and run `web-app/scripts/*.mjs`, so deleting either fails `image web-app` and `image science` on the pull request.

## Changing the rules

Edit `changed-paths.sh` and try it on a list of paths before pushing:

```bash
printf 'docs/kilavuz/order.md\n' > /tmp/changed.txt
bash .github/scripts/changed-paths.sh /tmp/changed.txt
```

Not covered here: the live checks (`test-e2e.mjs`, `test-saga.ps1`, `test:e2e:live`) need a running stack, and `test:e2e:auth` is left to `test-all.ps1 -Browser`.
