---
name: local-development
description: Run and debug EMSmart2.0 locally with the .NET 8 e2 CLI and Docker Compose. Use for local DB setup or teardown, Seeder fixtures, API or SQS worker smoke tests, live queue switching, and local logs, traces, SQL, or audit evidence.
---

# Local EMSmart

Run `e2` directly from inside any E2 worktree if `development/e2` is on `PATH` (`--backend` is auto-detected from `$PWD`), or run `./development/e2` (`.\development\e2.cmd` on Windows) from the tooling root with `--backend <path>` (or `dev.local.json`). Once `e2 up` is running, `seed*`, `clean`, `build`, and `worker` inherit the running stack's `--backend` automatically.

1. Pick an approved scratch DB name ending in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`).
2. Start the stack: `e2 up --db <db> --detach --json` (add `--worker-queue <queue-id>`, e.g. `encounter-import-queue`, for SQS worker flows, `--with-billing-rules` for Billing Rules, or repeatable `--feature <name>=<true|false>` / `--env <KEY>=<VALUE>` for feature flags and config overrides). This auto-starts missing Docker containers, auto-initializes a missing scratch DB + Floci queues (a new migration set builds a cached migration bundle once and takes ~2-3m; watch stderr for progress), pre-builds targets (`--no-build` to skip), starts `api` + `audit-inbox`, and waits for readiness. Always pass `--detach`.
3. To seed fixtures: find entity/table names with `e2 seed-schema --search <text> --json` and inspect EF fields (`PascalCase`) and Postgres columns (`snake_case`) with `e2 seed-schema --entity <Name> --json`, then run `e2 seed --db <db> --spec-file fixture.json --json` (`camelCase` spec JSON; `key` <= 22 chars and `SEED-SPEC-<key>:<encounterKey>` <= 32 chars total; `provider`/`payor` accept a plain name string like `"MEDICARE"` or an object with `properties`; use `--dry-run` to preview; check `succeeded`, `persisted`, and `entities.encounters[]` which includes `id`, `key`, `legacyAccountId`, and `urls.encounter`). Or seed a checked-in scenario with `e2 seed --db <db> --scenario dev-default --json` (`e2 seed-list` shows each scenario's description; `e2 seed-validate --scenario <name>` checks one offline). Generic `entities` can link to `"provider"`, `"<encounterKey>"`, or `"<encounterKey>.provider|payor|patient"`, and `PatientCoverage` rows inherit approval-ready subscriber demographics from the linked patient unless overridden.
4. Probe `curl --max-time 30 http://127.0.0.1:5001/_health/ready`, then call fixture URLs under `/v1/` (loopback needs no bearer token; live OpenAPI JSON is at `http://127.0.0.1:5001/v1/swagger/specification.json`, reported as `swaggerUrl` in `e2 up` / `e2 status`; E2 HTTP JSON uses `snake_case`, e.g. `display_name`). For `PUT /v1/encounters`, round `loaded_mileage`/`total_mileage` to 1 decimal and map `GET /v1/encounters/{id}` `financial.ledger` Charge rows into `financial.charges` (never send `financial: null`).
5. Gather evidence with the commands below. E2 does not log successful HTTP requests at `Information`, so use `e2 traces` for successful HTTP/SQL checks and `e2 logs` for warnings/errors/startup. When running E2 `dotnet test` suites, use targeted `--filter` and a timeout (e.g. `timeout 120 dotnet test ... --filter ...`).
6. Tear down with `e2 down --drop-db --json` (drops the scratch DB while keeping the reusable `emsmart_tpl_*` template DB for fast future runs). Report the database, fixture IDs, and observed API/worker result.

| Command | Use |
| --- | --- |
| `e2 status [--json]` | Show live service PIDs, health, URLs, active env overrides, and worker queue. |
| `e2 worker (<queue-id> [--no-build] \| --list) [--json]` | Pre-build and switch `worker-app` to another queue live without restarting `api`, or list valid queue IDs. |
| `e2 frontend (<path> [--wait-timeout <sec>] \| --stop) [--json]` | Start, switch, or stop the Angular UI (`local-full-stack`, auto-resolving `.nvmrc` Node) without restarting `api` or `worker-app`. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [-i\|--ignore-case] [--exclude <text>] [--level <lvl>] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to active stack DB & start time; `--all-sessions` for history; `--console` for local stdout/stderr log files). |
| `e2 traces [--service WebApi] [--grep <text>] [--trace-id <id>] [--all-sessions] [--all-spans] [--json]` | Find Tempo traces (auto-scoped to active session & server spans) or inspect spans (human output prints HTTP status, SQL preview, and exceptions). |
| `e2 sql --db <db> --query "SELECT ..." --json` | Check rows in a read-only Postgres transaction (inspect columns with `e2 seed-schema` or `information_schema.columns`). For rare scratch-DB writes, use `docker exec local-development-db-1 psql -U postgres -d <db> -c "..."`. |
| `e2 audit [--entity "Provider Profile" --id <id>] --json` | Check captured Audit Inbox changes (`http://127.0.0.1:5088`). Prints available entity/field/action names if a filter returns 0 rows. Use `--status` to check the consumer. |

Follow [AGENTS.md](../../../AGENTS.md) for safety rules and feature-flag hot reload.
