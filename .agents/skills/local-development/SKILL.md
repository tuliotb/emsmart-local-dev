---
name: local-development
description: Run and debug EMSmart2.0 locally with the .NET 8 e2 CLI and Docker Compose. Use for local DB setup or teardown, Seeder fixtures, API or SQS worker smoke tests, live queue switching, and local logs, traces, SQL, or audit evidence.
---

# Local EMSmart

Run `e2` directly from inside any E2 worktree if `development/e2` is on `PATH` (`--backend` is auto-detected from `$PWD`), or run `./development/e2` (`.\development\e2.cmd` on Windows) from the tooling root with `--backend <path>` (or `dev.local.json`).

1. Pick an approved scratch DB name ending in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`).
2. Start the stack: `e2 up --db <db> --detach --json` (add `--worker-queue <queue-id>`, e.g. `encounter-import-queue`, for SQS worker flows, `--with-billing-rules` for Billing Rules, or repeatable `--feature <name>=<true|false>` / `--env <KEY>=<VALUE>` for feature flags and config overrides). This auto-starts missing Docker containers, auto-initializes a missing scratch DB + Floci queues (a new migration set builds a cached migration bundle once and takes ~2-3m; watch stderr for progress), pre-builds targets (`--no-build` to skip), starts `api` + `audit-inbox`, and waits for readiness. Always pass `--detach`.
3. To seed fixtures: inspect `PascalCase` EF fields with `e2 seed-schema --entity <Name> --json`, then run `e2 seed --db <db> --spec-file fixture.json --json` (`camelCase` spec JSON; `key` <= 22 chars and `SEED-SPEC-<key>:<encounterKey>` <= 32 chars total; use `--dry-run` to preview; check `succeeded`, `persisted`, and `entities.*`). Note: `--scenario basic` only seeds lookup tables and payors, not providers or patients.
4. Probe `curl --max-time 30 http://127.0.0.1:5001/_health/ready`, then call fixture URLs under `/v1/` (loopback needs no bearer token; E2 HTTP request and response JSON uses `snake_case`, e.g. `display_name`).
5. Gather evidence with the commands below. E2 does not log successful HTTP requests at `Information`, so use `e2 traces` for successful HTTP/SQL checks and `e2 logs` for warnings/errors/startup. When running E2 `dotnet test` suites, use targeted `--filter` and a timeout (e.g. `timeout 120 dotnet test ... --filter ...`).
6. Tear down with `e2 down --drop-db --json` (drops the scratch DB while keeping the reusable `emsmart_tpl_*` template DB for fast future runs). Report the database, fixture IDs, and observed API/worker result.

| Command | Use |
| --- | --- |
| `e2 status [--json]` | Show live service PIDs, health, URLs, active env overrides, and worker queue. |
| `e2 worker (<queue-id> [--no-build] \| --list) [--json]` | Pre-build and switch `worker-app` to another queue live without restarting `api`, or list valid queue IDs. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [-i\|--ignore-case] [--exclude <text>] [--level <lvl>] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to active stack DB & start time; `--all-sessions` for history; `--console` for local stdout/stderr log files). |
| `e2 traces [--service WebApi] [--grep <text>] [--trace-id <id>] [--all-sessions] [--all-spans] [--json]` | Find Tempo traces (auto-scoped to active session & server spans) or inspect spans (human output prints HTTP status, SQL preview, and exceptions). |
| `e2 sql --db <db> --query "SELECT ..." --json` | Check rows in a read-only Postgres transaction (common columns: `provider.display_name`, `payor.name`, `encounter.encounter_number`). For rare scratch-DB writes, use `docker exec local-development-db-1 psql -U postgres -d <db> -c "..."`. |
| `e2 audit [--entity "Provider Profile" --id <id>] --json` | Check captured Audit Inbox changes (`http://127.0.0.1:5088`). Prints available entity/field/action names if a filter returns 0 rows. Use `--status` to check the consumer. |

Follow [AGENTS.md](../../../AGENTS.md) for safety rules, feature-flag hot reload, and common API routes.
