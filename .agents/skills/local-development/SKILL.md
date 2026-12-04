---
name: local-development
description: Run and debug EMSmart2.0 locally with the .NET 8 e2 CLI and Docker Compose. Use for local DB setup or teardown, Seeder fixtures, API or SQS worker smoke tests, live queue switching, and local logs, traces, SQL, or audit evidence.
---

# Local EMSmart

Run `e2` directly from inside any E2 worktree if `development/e2` is on `PATH` (`--backend` is auto-detected from `$PWD`), or run `./development/e2` (`.\development\e2.cmd` on Windows) from the tooling root with `--backend <path>` (or `dev.local.json`).

1. Pick an approved scratch DB name ending in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`).
2. Start the stack: `e2 up --db <db> --detach --json` (add `--worker-queue <queue-id>`, e.g. `encounter-import-queue`, when testing an SQS worker flow, or `--with-billing-rules` for Billing Rules). This auto-starts missing Docker containers, auto-initializes a missing scratch DB + Floci queues, pre-builds targets (`--no-build` to skip), starts `api` + `audit-inbox`, and waits for readiness. Always pass `--detach`.
3. To seed data first or add fixtures: inspect fields with `e2 seed-schema --entity <Name> --json`, then run `e2 seed --db <db> --spec-file fixture.json --json` (keep `SEED-SPEC-<key>:<encounterKey>` at most 32 chars total; use `--dry-run` to preview; check `persisted` before relying on IDs).
4. Probe `curl --max-time 30 http://127.0.0.1:5001/_health/ready`, then call fixture URLs under `/v1/` (loopback needs no bearer token).
5. Gather evidence with the commands below. Every mode sends Serilog logs to Loki and OTLP traces to Tempo. When running E2 `dotnet test` suites, use targeted `--filter` and a timeout (e.g. `timeout 120 dotnet test ... --filter ...`).
6. Tear down with `e2 down --drop-db --json` (or `e2 down --json` and `e2 db-drop --db <db> --yes --json`). Report the database, fixture IDs, and observed API/worker result.

| Command | Use |
| --- | --- |
| `e2 status [--json]` | Show live service PIDs, health, URLs, and worker queue. |
| `e2 worker <queue-id> [--json]` | Switch `worker-app` to another queue live without restarting `api`. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [--exclude <text>] [--level <lvl>] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to active stack DB & start time; `--all-sessions` for history; `--console` for local stdout/stderr log files). |
| `e2 traces [--service WebApi] [--trace-id <id>] --json` | Find Tempo traces or inspect spans. |
| `e2 sql --db <db> --query "SELECT ..." --json` | Check rows in a read-only Postgres transaction. |
| `e2 audit [--entity Encounter --id <id>] --json` | Check captured Audit Inbox changes (`http://127.0.0.1:5088`). Use `--status` to check the consumer. |

Follow [AGENTS.md](../../../AGENTS.md) for safety rules and common API routes.
