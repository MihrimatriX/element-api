# Jenkins CI (path-based Multibranch)

This is the optional, self-hosted pipeline. The pull request gate is GitHub Actions since 2026-11-28; see [CI-GITHUB.md](./CI-GITHUB.md). The root [`Jenkinsfile`](../Jenkinsfile) selects stages from `git diff` paths.

## Local / host controller (this repo)

```powershell
pwsh -NoProfile -File ./deploy/scripts/jenkins-up.ps1
# UI: http://127.0.0.1:8085
# Stop: pwsh -NoProfile -File ./deploy/scripts/jenkins-up.ps1 -Down
```

Compose file: [`docker-compose.jenkins.yml`](../docker-compose.jenkins.yml) (`jenkins/jenkins:lts-jdk21`). On first boot the script prints `initialAdminPassword`.

One command prints the setup wizard's "Administrator password":

```powershell
docker exec element-jenkins cat /var/jenkins_home/secrets/initialAdminPassword
```

After the wizard (or API bootstrap), local admin credentials live in gitignored `docker/.jenkins-local-admin.txt` (never commit). Log in at http://127.0.0.1:8085 as user `admin`.

The stock image does not bundle Node 22 / .NET 10 / JDK+Maven / `pwsh`. Use this controller to wire up jobs, and attach a Windows/Linux agent with those tools (or build a custom agent image) before you expect green Multibranch builds. Until an agent is provisioned, the first Multibranch builds fail on missing tools. This is expected.

Job DSL files, ready to paste:

| File | Purpose |
|------|---------|
| [`deploy/jenkins/job-dsl-multibranch.groovy`](../deploy/jenkins/job-dsl-multibranch.groovy) | Multibranch `element-api` job that runs the root `Jenkinsfile` |
| [`deploy/jenkins/job-dsl-nightly.groovy`](../deploy/jenkins/job-dsl-nightly.groovy) | Nightly cron job that runs `deploy/jenkins/Jenkinsfile.nightly` |

Repo: `https://github.com/MihrimatriX/element-api.git`

## Multibranch job setup (operator)

### A. UI (any Jenkins host)

1. Install plugins: **Pipeline**, **Git**, **GitHub Branch Source**, **Pipeline: Multibranch**, optionally **Job DSL**.
2. **Credentials** → add GitHub PAT (or GitHub App) id `github-element-api` (read repo + PR).
3. New Item → **Multibranch Pipeline** → name `element-api`.
4. Branch Sources → GitHub → owner `MihrimatriX` / repo `element-api` → credentials above.
5. Build configuration → **by Jenkinsfile** → Script Path: `Jenkinsfile` (repo root).
6. Scan Multibranch Pipeline Triggers → periodically (e.g. 1 day) or webhook.
7. Save → **Scan Repository Now**.

### B. Job DSL (faster on a prepared controller)

1. Install **Job DSL** plugin.
2. Create credentials with id `github-element-api` (it must match the Groovy file), type Username + PAT (or GitHub App). Without them, branch indexing of the public repo still works but hits GitHub's anonymous API rate limit, and scans can sleep for minutes. The nightly Job DSL also expects this id.
3. New Item → Freestyle `seed-element-api` → build step **Process Job DSLs** → look on filesystem → path to `deploy/jenkins/job-dsl-multibranch.groovy` (or paste file contents). On the compose controller the same files are mounted at `/var/jenkins_casc_hints/`.
4. Build seed → confirm folder job `element-api` → Scan Now.
5. Optionally also process `job-dsl-nightly.groovy`.

Script Console seed (controller already has Job DSL + mount):

```groovy
def script = new File('/var/jenkins_casc_hints/job-dsl-multibranch.groovy').text
def jm = new javaposse.jobdsl.plugin.JenkinsJobManagement(System.out, [:], new File('.'))
new javaposse.jobdsl.dsl.DslScriptLoader(jm).runScript(script)
```

### Merge gate

- GitHub: Settings → Branches → protect `main` → **Require status checks** → select the Jenkins check name (often `continuous-integration/jenkins/pr-merge` or the Multibranch job/branch name after first PR build).
- Equivalent: require the Multibranch PR build to be green before merge.

### Agents

Windows or Linux agents need: Node 22+, .NET 10 SDK, JDK 21 + Maven, PowerShell 7 (`pwsh`), Git. The Playwright stage installs Chromium via `npx playwright install chromium` and starts science-service with `dotnet run`.

Optional compose smoke: set job env `RUN_COMPOSE_SMOKE=1` and Docker available on the agent (`deploy/scripts/jenkins-compose-smoke.ps1`).

## Path → stage matrix

| Path prefix | Stages |
|-------------|--------|
| `order-service/**` | `npm ci` + `npm run check` + `npm test` |
| `web-app/**` | lint + unit test + Playwright `test:e2e` |
| `science-service/**` | .NET unit suite + Playwright `test:e2e` (the atlas specs read its API); `science-service/Data/**` also runs the web stage |
| `web-app/public/openapi.json` | also the .NET unit suite (science-service serves this contract) |
| `*-service/**` (.NET) / `shared-lib/**` / `deploy/tests/**` | `deploy/scripts/test-unit.ps1` |
| `gateway-service/**` | same .NET unit suite (includes RateLimit / API key tests) |
| `wallet-service/**` | `mvn test` |
| `inventory-service/**` | `mvn test` |
| `docker/**`, compose, Caddy, deploy scripts | optional compose smoke if `RUN_COMPOSE_SMOKE=1`: gateway `/health*` and `/api/v2/elements/fe` |
| `docs/**`, `TODO.md`, most `*.md` only | skip heavy builds (docs-only stage) |
| `Jenkinsfile`, `docs/CI-JENKINS.md` | light re-run of order + web |

Shared / compose / gateway changes also pull order when those prefixes match (see Jenkinsfile).

## Nightly full suite

Job DSL: `deploy/jenkins/job-dsl-nightly.groovy` (cron `H 2 * * 1-5`), or create manually:

```powershell
pwsh -NoProfile -File ./deploy/scripts/test-all.ps1 -Configuration Review -Integration
# Optional when stack is up:
# pwsh -NoProfile -File ./deploy/scripts/test-all.ps1 -Live -Browser -WebBase http://localhost:6241
```

Path-based CI can miss breaks that span several services; the nightly run catches those.

## Alignment with local scripts

| Local | Jenkins |
|-------|---------|
| `npm --prefix order-service run check` / `test` | order-service stage |
| `npm --prefix web-app run lint` / `test` | web-app stage |
| `npm --prefix web-app run test:e2e` | Playwright smoke stage |
| `./deploy/scripts/test-unit.ps1` | dotnet unit stage |
| `mvn test` in wallet/inventory | Java stages |
| `./deploy/scripts/test-all.ps1` | nightly job (not every PR) |
| `present-platform.ps1` | not in CI; local/demo only |

## Playwright suites

Three suites live under `web-app/`, each with its own config. Jenkins runs only the first one.

| Suite | Command | Covers | Needs | Runs in |
|-------|---------|--------|-------|---------|
| `e2e/` | `npm run test:e2e` (`playwright.config.ts`) | atlas, record pages, lab, notebook path, system guide, accounts-off pages; desktop and mobile | nothing running: it starts science-service on :5080 and Vite on :5173 (accounts off) | Jenkins "Playwright smoke" stage (`web-app/**` or `science-service/**` changed); `test-all.ps1 -Browser` |
| `e2e-auth/` | `npm run test:e2e:auth` (`playwright.auth.config.ts`) | register, login, logout against an in-browser identity mock; desktop and mobile | nothing running: it starts Vite on :5174 (accounts on) | `test-all.ps1 -Browser` |
| `e2e-live/` | `npm run test:e2e:live` (`playwright.live.config.ts`) | one commerce journey: register, welcome grant, buy, saga to "Teslim", sell back | the full Docker stack (`WEB_BASE`, default http://localhost:6241) | `test-all.ps1 -Live` |

The nightly job runs `test-all.ps1 -Integration` (both .NET integration projects) without `-Browser` or `-Live`, so `e2e-auth` and `e2e-live` run only when someone passes those switches.
