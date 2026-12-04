# EMSmart local development

Standalone .NET 8 local dev tooling for EMSmart2.0 (E2). Put `development/e2` on `PATH` (for example `ln -s "$PWD/development/e2" ~/.local/bin/e2`) to run `e2` from any E2 worktree, or run `./development/e2` (`.\development\e2.cmd` on Windows) from the tooling root. Backend resolution order: `--backend <path>`, current E2 worktree (`$PWD`), then `dev.local.json`.

## Safety

- Pass the user-authorized `--db <name>` explicitly to commands that use a database. Scratch database names must end in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`) and never contain `prod`, `stage`, or `preprod`.
- Leave `emsmart-local`, other database targets, and shared Docker volumes alone without explicit approval. Ask before adopting a populated database.
- Always pass `--detach` to `e2 up` in agent sessions (foreground `e2 up` blocks until interrupted). Bound external probes and test runs with explicit timeouts (e.g. `curl --max-time 30`, `timeout 120 dotnet test ... --filter ...`).
- Run `e2 down --drop-db` (or `e2 down` + `e2 db-drop --db <db> --yes`) after testing. Keep `dev.local.json` out of Git.

## Fast path

Replace `<db>` and `<Name>` before running commands.

| Command | Use |
| --- | --- |
| `e2 up --db <db> [--worker-queue <queue-id>] [--with-billing-rules] [--frontend <path>] [--full] [--no-audit] --detach --json` | Auto-start Docker containers, auto-init missing scratch DB, pre-build targets (`--no-build` to skip), start `api` + `audit-inbox` (and optional services), and wait for readiness. |
| `e2 seed-schema [--entity <Name>] --json` | Inspect EF fields, relations, and enum values before writing a fixture. |
| `e2 seed --db <db> --spec-file fixture.json --json` | Seed a declarative fixture (`SEED-SPEC-<key>:<encounterKey>` max 32 chars total) or `--scenario basic\|realistic-population`. Check `persisted`, IDs, and URLs in the report. |
| `e2 status [--json]` | Show live service PIDs, health, URLs, worker queue, and log paths. |
| `e2 worker <queue-id> [--json]` | Live-switch `worker-app` to another SQS queue without restarting `api`. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [--exclude <text>] [--level <lvl>] [--db <db>] [--all-sessions] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to the active stack's DB and start time; reports `truncated`), or pass `--console` to tail local process stdout/stderr (available live and after `e2 down`). |
| `e2 traces [--service WebApi] [--trace-id <id>] --json` | Find Tempo traces or inspect one trace's spans. |
| `e2 sql --db <db> --query "SELECT ..." --json` | Query Postgres in a read-only transaction (tables and columns are `snake_case`, e.g. `encounter`, `provider_id`; enums are native Postgres text values). |
| `e2 audit [--entity Encounter --id <id>] --json` | Inspect changes captured by Audit Inbox (`http://127.0.0.1:5088`). |
| `e2 down [--drop-db] --json` | Stop all local services, free ports, and optionally drop the scratch DB. |
| `e2 doctor --db <db> --json` | Check containers, database migrations, running processes, and Seeder freshness. |
| `e2 db-init --db <db> --json` | Explicitly initialize a scratch database and provision local Floci resources. |
| `e2 db-drop --db <db> --yes --json` | Drop a `local-v1` scratch database (refuses `emsmart-local`). |
| `e2 build api\|worker\|br\|audit\|seeder\|all` | Build the selected target. Add `--with-migrations` when editing migrations. |

Call `http://127.0.0.1:5001/v1/...` without a bearer token. Check readiness at `/_health/ready`. Common routes are `/v1/encounters/{id}/info`, `/v1/encounters/{id}/billing`, `/v1/encounters/{id}/financial`, `/v1/encounters/charge-transactions?encounterId={id}`, `/v1/encounter-note?EncounterId={id}`, `/v1/providers/{id}`, `/v1/payors/{id}`, and `/v1/payor-types/{id}`.

## Layout and verification

- `development/e2` and `development/e2.cmd` launch `tools/EMSmart.LocalCli` (.NET 8).
- `development/local-development` contains the Docker Compose stack (Postgres, Redis, Floci, Grafana/Loki/Tempo + provisioned dashboards) and Floci secrets.
- `development/audit-inbox` (.NET 8) consumes Floci `audit-queue` and serves the local Audit Inbox UI at `http://127.0.0.1:5088`.
- `tools/EMSmart.Seeder` (.NET 8) contains declarative `SpecScenario` fixtures, `basic` and `realistic-population` scenarios, and curated reference data.

Run these checks with the .NET 8 SDK (Seeder export tests also need Python 3):

```sh
dotnet test tests/LocalCli.UnitTests/LocalCli.UnitTests.csproj
dotnet test development/audit-inbox.tests/AuditInbox.Tests.csproj
dotnet test tests/Seeder.IntegrationTests/Seeder.IntegrationTests.csproj -p:EmsmartBackendRoot=<absolute-backend-path> -p:SkipMigrations=true
```

For end-to-end fixture creation, smoke testing, worker checks, and teardown steps, load [local-development](.agents/skills/local-development/SKILL.md).
