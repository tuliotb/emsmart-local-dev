# EMSmart local development

Standalone .NET 8 local dev tooling for EMSmart2.0 (E2). Put `development/e2` on `PATH` (for example `ln -s "$PWD/development/e2" ~/.local/bin/e2`) to run `e2` from any E2 worktree, or run `./development/e2` (`.\development\e2.cmd` on Windows) from the tooling root. Backend resolution order: `--backend <path>`, current E2 worktree (`$PWD`), running stack's backend (for `seed*`/`clean`/`build`/`worker`), then `dev.local.json`.

## Safety

- Pass the user-authorized `--db <name>` explicitly to commands that use a database. Scratch database names must end in `-local`, `-dev`, `-test`, or `-tests` (e.g. `am21776-local`) and never contain `prod`, `stage`, or `preprod`.
- Leave `emsmart-local`, other database targets, and shared Docker volumes alone without explicit approval. Ask before adopting a populated database.
- Always pass `--detach` to `e2 up` in agent sessions (foreground `e2 up` blocks until interrupted). Bound external probes and test runs with explicit timeouts (e.g. `curl --max-time 30`, `timeout 120 dotnet test ... --filter ...`).
- Run `e2 down --drop-db` (or `e2 down` + `e2 db-drop --db <db> --yes`) after testing. That drops the scratch DB and keeps the reusable `emsmart_tpl_*` migration template database for fast future runs. Keep `dev.local.json` out of Git.

## Fast path

Replace `<db>` and `<Name>` before running commands.

| Command | Use |
| --- | --- |
| `e2 up --db <db> [--worker-queue <queue-id>] [--with-billing-rules] [--feature <name>=<true\|false>] [--env <KEY>=<VALUE>] [--frontend <path>] [--full] [--no-audit] --detach --json` | Auto-start Docker containers, auto-init missing scratch DB (first run per migration set builds a cached migration bundle and can take ~2-3m; stderr reports each phase), pre-build targets (`--no-build` to skip), start `api` + `audit-inbox` (and optional services), and wait for readiness. |
| `e2 restart [--feature <name>=<true\|false>] [--env <KEY>=<VALUE>] [--clear-overrides] [--build] [--worker-queue <queue-id>] [--frontend <path> \| --no-frontend] --json` | Restart backend services in place (keeping DB and live frontend intact, `--no-build` by default) while merging feature/env overrides. |
| `e2 seed-schema [--entity <Name> \| --search <text>] --json` | Search EF entity/table names (`--search`) or inspect EF fields (`PascalCase`), SQL column names (`snake_case`), relations, and enum values (`--entity`) before writing a fixture or query. |
| `e2 seed --db <db> --spec-file fixture.json --json` | Seed a declarative `camelCase` fixture (`key` <= 22 chars; with encounters, `SEED-SPEC-<key>:<encounterKey>` <= 32 chars total so `key` + `encounterKey` <= 21; `provider` and `payor` accept either a string name shorthand like `"MEDICARE"` or an object with `properties`; encounters support `status`, ordered `payors`, `charges` with optional `key`/`status`, and `credits` with `chargeKey`/`denialCodes`) or a checked-in scenario with `--scenario <name>` (`e2 seed-list` shows them: `basic`, `dev-default`, `billing-workflow`, `mileage-reconciliation`). Every run first ensures baseline lookups (levels of service, track and steps, payor types, payors, HCPCS codes, diagnoses). Check `succeeded`, `persisted`, `entities.*`, and `entities.createdIds` in the JSON report. |
| `e2 status [--json]` | Show live service PIDs, health, URLs, active env overrides, worker queue, unmanaged port listeners, and log paths. |
| `e2 worker <queue-id> [--no-build] [--json]` / `e2 worker --list` | Pre-build `worker` (`--no-build` to skip) and live-switch `worker-app` to another SQS queue without restarting `api`, or list valid queue IDs. |
| `e2 frontend <path> [--wait-timeout <sec>] [--json]` / `e2 frontend --stop` | Attach, switch, or stop the Angular frontend (`local-full-stack`, verifying Node matches `.nvmrc` or `E2_NODE_BIN`) against a running stack without restarting `api` or `worker-app`. |
| `e2 logs [--service api\|worker-app\|all] [--trace-id <id>] [--grep <text>] [-i\|--ignore-case] [--exclude <text>] [--level <lvl>] [--db <db>] [--all-sessions] [--console] [--json]` | Inspect structured, deduplicated Loki logs (auto-scoped to the active stack's DB and start time; reports `truncated`), or pass `--console` to tail local process stdout/stderr (available live and after `e2 down`). |
| `e2 traces [--service WebApi] [--grep <text>] [--trace-id <id>] [--all-sessions] [--all-spans] [--json]` | Find Tempo traces (auto-scoped to active session start and server spans to filter out Floci/Loki client noise) or inspect spans (human output includes HTTP status, SQL statement preview, and exception details). |
| `e2 sql --db <db> --query "SELECT ..." --json` | Query Postgres in a read-only transaction (tables and columns are `snake_case`; enums are native Postgres text values). |
| `e2 audit [--entity <name> --id <id>] --json` | Inspect changes captured by Audit Inbox (`http://127.0.0.1:5088`). Uses exact entity names (e.g. `"Provider Profile"`, `"Encounter"`) and hints available values when a filter matches 0 rows. |
| `e2 down [--drop-db] --json` | Stop all local services, free ports, and optionally drop the scratch DB. |
| `e2 doctor --db <db> --json` | Check containers, database migrations, running processes, and Seeder freshness. |
| `e2 db-init --db <db> --json` | Explicitly initialize a scratch database and provision local Floci resources. |
| `e2 db-drop --db <db> --yes --json` | Drop a `local-v1` scratch database (refuses `emsmart-local`) and delete its scoped Floci queues. |
| `e2 prune [--dry-run] --json` | Remove stale `emsmart_tpl_*` template databases and orphaned `local-*` Floci queues. |
| `e2 build api\|worker\|br\|audit\|seeder\|all` | Build the selected target. Add `--with-migrations` when editing migrations. |

## E2 API, feature flags, and observability notes

- **API & schema casing:** Call `http://127.0.0.1:5001/v1/...` without a bearer token (`/_health/ready` for readiness; live OpenAPI spec is at `http://127.0.0.1:5001/v1/swagger/specification.json`, also reported as `swaggerUrl` by `e2 up` / `e2 status`). E2 HTTP JSON uses `snake_case`, Seeder `--spec` JSON uses `camelCase`, and `e2 seed-schema` reports both EF `PascalCase` names and Postgres `snake_case` `column` names. Note for `PUT /v1/encounters`: `GET /v1/encounters/{id}` returns `financial.ledger` and 3-decimal mileage (`12.700`), while `PUT /v1/encounters` expects `financial.charges` mapped from Charge rows and 1-decimal mileage (never send `financial: null`).
- **SQL writes:** `e2 sql` is read-only. If a test genuinely needs a direct write on a scratch DB (never `emsmart-local`), run `docker exec local-development-db-1 psql -U postgres -d <db> -c "..."`.
- **Feature flags:** `e2 up` strips inherited `__` environment variables and sets `FeatureManagement__Enabled=false` by default (reading `FeatureFlags:<name>` from configuration). Pass repeatable `--feature <name>=<true|false>` (sets `FeatureFlags__<name>` on `api`, `worker-app`, and `billing-rules-worker`) or `--env <KEY>=<VALUE>` (for example `--env FeatureManagement__Enabled=true`) to `e2 up`. To flip a flag without restarting, edit `FeatureFlags` in `src/WebApi/appsettings.Development.json` and, if `worker-app` is running, `src/WorkerApp/appsettings.Development.json` (each process reads its own file and hot-reloads unless overridden by an env var), then revert before finishing.
- **Logs vs traces:** E2 does not log successful HTTP requests or MediatR commands at `Information`. Use `e2 traces` for successful HTTP/SQL evidence and `e2 logs` for warnings, errors, exceptions, and startup diagnostics.

## Layout and verification

- `development/e2` and `development/e2.cmd` launch `tools/EMSmart.LocalCli` (.NET 8).
- `development/local-development` contains the Docker Compose stack (Postgres, Redis, Floci, Grafana/Loki/Tempo + provisioned dashboards) and Floci secrets.
- `development/audit-inbox` (.NET 8) consumes Floci `audit-queue` and serves the local Audit Inbox UI at `http://127.0.0.1:5088`.
- `tools/EMSmart.Seeder` (.NET 8) seeds declarative JSON specs through an EF-model-driven engine; checked-in scenarios live in `tools/EMSmart.Seeder/scenarios/*.json`.

Run these checks with the .NET 8 SDK (the Seeder tests also need Docker):

```sh
dotnet test tests/LocalCli.UnitTests/LocalCli.UnitTests.csproj
dotnet test development/audit-inbox.tests/AuditInbox.Tests.csproj
dotnet test tests/Seeder.IntegrationTests/Seeder.IntegrationTests.csproj -p:EmsmartBackendRoot=<absolute-backend-path>
```

For end-to-end fixture creation, smoke testing, worker checks, and teardown steps, load [local-development](.agents/skills/local-development/SKILL.md). `.claude/skills` is a copy of `.agents/skills`, not a symlink, because Windows checks symlinks out as plain files. Edit both; CI fails if they differ.
