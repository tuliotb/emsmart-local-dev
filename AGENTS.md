# EMSmart local development

This repo contains standalone local dev tooling for EMSmart2.0 (E2). Run commands from the tooling root. Select an E2 checkout with `--backend <path>` or set `backend` in `dev.local.json`. Paths in that file are relative to the tooling root.

## Safety

- Pass the user-authorized `--db <name>` explicitly to commands that use a database. Scratch database names must end in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`) and never contain `prod`, `stage`, or `preprod`.
- Leave `emsmart-local`, other database targets, and shared Docker volumes alone without explicit approval. Ask before adopting a populated database.
- Always pass `--detach` to `e2 up` in agent sessions (foreground `e2 up` and `development/aspire-prototype/run` block until interrupted). Bound external probes and test runs with explicit timeouts (e.g. `curl --max-time 30`, `timeout 120 dotnet test ... --filter ...`).
- Run `e2 down` after testing and drop temporary scratch databases with `e2 db-drop --db <db> --yes`. Keep `dev.local.json` out of Git.

## Fast path

Use `./development/e2` on macOS/Linux and `.\development\e2.cmd` in PowerShell or CMD. Replace `<db>` and `<Name>` before running commands.

| Command | Use |
| --- | --- |
| `e2 doctor --db <db> --json` | Check containers, database migrations, running processes, and Seeder freshness. |
| `e2 db-init --db <db> --json` | Initialize the database and provision local Floci resources. |
| `e2 seed-schema [--entity <Name>] --json` | Inspect fields, relations, and enum values before writing a fixture. |
| `e2 seed --db <db> --spec-file fixture.json --json` | Seed a fixture (`SEED-SPEC-<key>:<encounterKey>` max 32 chars total). Check `persisted`, IDs, and URLs in the report. |
| `e2 build api\|worker\|br\|seeder\|all` | Build the selected target. Add `--with-migrations` when editing migrations. |
| `e2 up --only api [--worker-queue <queue-id>] --db <db> --detach --json` | Pre-build and start the loopback API (plus `worker-app` when `--worker-queue` is set) via Aspire 17 (`dnx`) and wait for readiness. Pass `--no-build` to skip pre-build. |
| `e2 status [--json]` | Show live Aspire resource states, health, and URLs. |
| `e2 worker <queue-id> [--json]` | Live-switch `worker-app` to another SQS queue without restarting the API. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [--exclude <text>] [--level <lvl>] [--db <db>] [--all-sessions] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to the active stack's DB and start time; reports `truncated`), or pass `--console` for raw Aspire stdout/stderr per resource. |
| `e2 traces [--service WebApi] [--trace-id <id>] --json` | Find Tempo traces or inspect one trace's spans. |
| `e2 sql --db <db> --query "SELECT ..." --json` | Query Postgres in a read-only transaction (tables and columns are `snake_case`, e.g. `encounter`, `provider_id`; enums are native Postgres text values). |
| `e2 audit [--entity Encounter --id <id>] --json` | Inspect changes captured by Audit Inbox. |
| `e2 down --json` | Stop the detached stack and free its ports. |
| `e2 db-drop --db <db> --yes --json` | Drop a `local-v1` scratch database after testing (refuses `emsmart-local`). |

Call `http://127.0.0.1:5001/v1/...` without a bearer token. Check readiness at `/_health/ready`. Common routes are `/v1/encounters/{id}/info`, `/v1/encounters/{id}/billing`, `/v1/encounters/{id}/financial`, `/v1/encounters/charge-transactions?encounterId={id}`, `/v1/encounter-note?EncounterId={id}`, `/v1/providers/{id}`, `/v1/payors/{id}`, and `/v1/payor-types/{id}`.

## Layout and verification

- `development/e2` and `development/e2.cmd` launch `tools/EMSmart.LocalCli`.
- `tools/EMSmart.Seeder` contains fixture generation, recipes, and curated reference data.
- `development/local-development` contains the shared Compose stack and Floci fixtures.
- `development/aspire-prototype/AppHost` runs Aspire 17.0.1 (discovered via root `aspire.config.json` and driven by .NET 10's built-in `dnx aspire.cli@17.0.1`, with no manual Aspire CLI install). `EMSmart2.0/global.json` pins the .NET 8 SDK, so `AppHost.cs` intentionally uses `AddProject` for E2's .NET 8 projects and `AddDotnetProject` only for .NET 10 `audit-inbox`; keep `AddProject` for E2 until E2 moves to the .NET 10 SDK.

Run these checks with .NET 8 and .NET 10. The Seeder export tests also need Python 3. Use an approved database scope before running Docker-backed tests.

```sh
dotnet test tests/LocalCli.UnitTests/LocalCli.UnitTests.csproj
dotnet test tests/Seeder.IntegrationTests/Seeder.IntegrationTests.csproj -p:EmsmartBackendRoot=<absolute-backend-path> -p:SkipMigrations=true
dotnet test development/audit-inbox.tests/AuditInbox.Tests.csproj
dotnet build development/aspire-prototype/AppHost/AspirePrototype.AppHost.csproj
```

For end-to-end fixture creation, smoke testing, worker checks, and teardown steps, load [local-development](.agents/skills/local-development/SKILL.md). For Aspire dashboard actions, frontend wiring, or external DB/AWS modes, read the [Aspire guide](development/aspire-prototype/README.md).
