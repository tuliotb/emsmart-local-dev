---
name: local-development
description: Run and debug EMSmart2.0 locally with the e2 CLI and Aspire 17. Use for local DB setup or teardown, Seeder fixtures, API or SQS worker smoke tests, live queue switching, and local logs, traces, SQL, or audit evidence.
---

# Local EMSmart

Run from the standalone tooling root. Use `./development/e2` on macOS/Linux or `.\development\e2.cmd` on Windows. Set `backend` in `dev.local.json` or pass `--backend <path>`.

1. Run `e2 doctor --db <db> --json`. Use a scratch DB name ending in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`). If a container is down, run `docker compose -f development/local-development/docker-compose.yml up -d`.
2. Run `e2 db-init --db <db> --json`. Check migration counts and Floci provisioning.
3. Run `e2 seed-schema --entity <Name> --json` to find EF fields before writing `entities[]`.
4. Run `e2 seed --db <db> --spec-file fixture.json --json` (keep `SEED-SPEC-<key>:<encounterKey>` at most 32 chars total). Use `--dry-run` to preview. Check `persisted` before relying on IDs.
5. After backend edits, `e2 up` pre-builds the target projects automatically (or run `e2 build api|worker|br|seeder|all` directly; pass `--no-build` to `e2 up` to skip pre-build, and `--with-migrations` when editing migrations).
6. Run `e2 up --only api --db <db> --detach --json`, or add `--worker-queue <queue-id>` (e.g. `encounter-import-queue`) when testing an SQS worker flow. Always pass `--detach` so the command returns once healthy. Probe `curl --max-time 30 http://127.0.0.1:5001/_health/ready`, then call the returned fixture URLs under `/v1/`. Loopback needs no bearer token.
7. Gather evidence with the commands below. API-only mode sends traces to local Grafana by default. When running E2 `dotnet test` suites for verification, use targeted `--filter` and wrap the command in a timeout (e.g. `timeout 120 dotnet test ... --filter ...`).
8. Run `e2 down --json` and confirm `e2 doctor --db <db> --json` reports no app processes. Drop your temporary scratch DB with `e2 db-drop --db <db> --yes --json` when finished. Report the database, fixture IDs, and observed API/worker result.

| Command | Use |
| --- | --- |
| `e2 status [--json]` | Show live Aspire resource states, health, and URLs. |
| `e2 worker <queue-id> [--json]` | Switch `worker-app` to another queue live without restarting the API. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [--exclude <text>] [--level <lvl>] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to active stack DB & start time; `--all-sessions` for history; `--console` for raw Aspire stdout/stderr). |
| `e2 traces [--service WebApi] [--trace-id <id>] --json` | Find traces or inspect spans. |
| `e2 sql --db <db> --query "SELECT ..." --json` | Check rows in a read-only Postgres transaction. |
| `e2 audit [--entity Encounter --id <id>] --json` | Check captured changes. Use `--status` to check the consumer. |

Use the database the user approved. Follow [AGENTS.md](../../../AGENTS.md) for safety rules and common API routes. For a frontend test or dashboard actions, see the [Aspire guide](../../../development/aspire-prototype/README.md).
