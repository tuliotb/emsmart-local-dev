# EMSmart with Aspire

A standalone C# AppHost runs the real EMSmart stack. Application projects keep their existing .NET versions and configuration. The main solution needs no Aspire references.

```sh
./development/aspire-prototype/run
```

The shell script restores the pinned EF tool and launches Aspire 17.0.1 through .NET 10's built-in `dnx aspire.cli@17.0.1` (no separate Aspire CLI install required). Aspire handles project builds, containers, process startup, health, logs, and shutdown.

Use `./development/e2 up` on macOS/Linux or `.\development\e2.cmd up` on Windows to launch the same AppHost with the local CLI (supports `--detach`, `--only api`, `--worker-queue <queue-id>`, `e2 status`, `e2 worker <queue-id>`, and `e2 logs --console`).

## Resources

| Resource | How Aspire runs it |
|---|---|
| Postgres and database | Native PostgreSQL integration, existing shared container and volume |
| Redis cache | Native Redis integration, existing shared container and volume |
| pgAdmin | PostgreSQL browser on port 5050, preconfigured server |
| Redis Insight | Redis browser on port 5540, preconfigured cache |
| Floci | Persistent container on port 4566; UI launches a sidecar through the local Docker socket |
| Grafana LGTM | Persistent container on port 3000, existing storage |
| Audit inbox | Local audit queue consumer and searchable history on port 5088, Floci mode only |
| API | Existing WebApi project, port 5001 |
| Billing Rules worker | Existing worker project, readiness on port 5002 |
| Frontend | Existing Angular `local-full-stack` command, port 4200 |
| WorkerApp | Existing E2 WorkerApp project, consumes identity messages when TLO is configured |
| Optional TLO and SOAP fixture host | Existing identity-verification projects, SOAP on port 5090 |
| Migration and seed tasks | On-demand child resources with play buttons and console logs |

The container names and volumes match the shared Compose stack. Aspire reuses these existing containers and retains persistent containers when the AppHost stops.
Floci's UI needs the Docker socket mounted in its container. The AppHost uses the Unix socket in `DOCKER_HOST` when set (required for OrbStack here), or `/var/run/docker.sock` otherwise. Set the environment variable `Emsmart__MountDockerSocket=false` to skip the mount when Docker blocks it. This mount grants Floci control of local Docker; use this setup only with a trusted local image. Recreate the existing Floci container after changing the mount to apply the change without deleting its volume.

Use `e2 db-init --db <name>` before starting Aspire. That command runs migrations and provisions Floci. Stop any existing app processes before starting another stack.

## Dashboard actions

Use the nesting arrow next to a resource to show its children. Press a child's play button to run it, then open its console logs for progress and results. Completed tasks can be run again.

- **api** has `migrate-api` and `migrate-billing-rules`. They run EF's `database update` against the selected database. The local tool manifest pins EF CLI 6.0.36 to match this repository's migrations pipeline.
- **seeder** discovers JSON recipes in this checkout's `tools/EMSmart.Seeder/Recipes`. Each `seed-*` child runs that recipe in upsert mode with the same database connection. The existing Seeder validates its target marker and prints the run report and generated IDs. **seed-billing-rules-metadata** runs the selected backend's Billing Rules host to seed rules, triggers, and their associations. Playing the parent lists the complete scenario catalog. Add a recipe and restart the AppHost to add another play button.
- **clean-seeded-data** deletes all local encounters, patients, and dependent business data while keeping migrations and reference data. The **rebuild-local-database** child stops the API and workers that are running, rebuilds and seeds the database, then restarts those applications and waits for their health checks. Its console shows each lifecycle step. A failed or canceled rebuild leaves applications stopped. Both actions reject databases outside the local Docker Postgres instance on port 5433.
- **worker-app** has **⋯ → Select queue and run**, available with its children collapsed. Choose a configured WorkerApp queue from the dropdown. This starts a stopped worker or restarts a running worker with the selected queue. The API already uses the same queue URLs, so requests for that flow reach the selected consumer. The selected ID appears as `QueueMessageTransport__queueId` in the worker's environment details; its console also records the resolved URL.
- Each `message-*` child has **Edit and run** beside its normal play button and in its action menu. The native dialog shows the decoded `JOB_MESSAGE.Body` from `src/WorkerApp/Properties/launchSettings.json`. Edit or paste a JSON object and submit to run it once. Invalid JSON stays in the dialog with an error; Cancel starts nothing. The AppHost preserves the envelope and message type and escapes the edited body automatically. This direct run bypasses SQS.

Message edits and queue selections last for the current AppHost session. Reopening a dialog shows the last submitted value; the normal play button reuses that value. Restarting the AppHost restores the launch-profile examples and configured default queue. The JSON field is Aspire's native single-line input. The launch profiles remain unchanged by dashboard edits.

The queue dropdown discovers IDs from the selected backend's WorkerApp configuration and excludes queues consumed by other services: Billing Rules V2, TLO requests, audit, scheduled batching, and EMSafe. It uses the current database-scoped local URLs or selected AWS sandbox URLs. Queues must already be provisioned by the shared environment setup.

The initial WorkerApp queue is `identity-verification-queue` when TLO is configured, otherwise `worker-queue`. To start with a specific queue from the CLI, pass `./development/e2 up --only api --worker-queue encounter-import-queue --db <db> --detach`; switch queues live with `./development/e2 worker <queue-id>` (or use the dashboard dropdown). To persist a different default, add `"WorkerQueueId": "encounter-advancement-queue"` under `Emsmart` in `AppHost/appsettings.Development.json`. One WorkerApp instance consumes one queue at a time.

WorkerApp queues use a one-second idle poll in this AppHost so an idle worker can shut down within Aspire's process-stop grace period when switching queues.

The Billing Rules V2 queue consumer is named `billing-rules-worker` to distinguish it from the general WorkerApp. Its health check targets `127.0.0.1`, matching the worker's HTTP listener.

## Database browsers and Grafana

- [pgAdmin](http://localhost:5050) connects to Postgres without a separate login. Expand **Servers → postgres → Databases** and select the configured database.
- [Redis Insight](http://localhost:5540) has the **cache** connection preconfigured. Open it to browse keys or use its CLI.
- [Grafana](http://localhost:3000) loads dashboard JSON from [`grafana/dashboards`](grafana/dashboards). Files appear in the **EMSmart** folder within ten seconds. See the [provisioning guide](grafana/README.md) for format and container setup.
- [Audit inbox](http://localhost:5088) captures the selected target's Floci audit queue. Filter by entity, ID, field, action, user, or time; inspect before/after values and the original SQS body. History survives restarts in queue-scoped SQLite files. See the [inbox guide](../audit-inbox/README.md) for storage, message formats, and publishing behavior.

## Local user display name

Local authentication and new audit records use **Local Developer** by default. To use a personal label, set `LocalDevelopment:Identity:DisplayName` in the AppHost configuration, or pass it at startup:

```sh
./development/aspire-prototype/run --LocalDevelopment:Identity:DisplayName="Local Engineer"
```

Aspire passes this setting to the backend. Empty or whitespace-only values fall back to **Local Developer**. Restart Aspire after changing the setting; existing audit records retain their original names.

## Frontend selection

Requires Docker, .NET SDKs 8 and 10.0.201, and the frontend's Node version and installed dependencies. First run downloads Aspire 17.0.1 and its CLI bundle via .NET 10 `dnx` (no manual `aspire` CLI installation needed).

Set `backend`, `frontend`, and `database` in the tooling repo's `dev.local.json`. Relative paths in that file start at the tooling root. To override those settings for one run:

```sh
./development/aspire-prototype/run \
  --Emsmart:Backend=../EMSmart2.0 \
  --Emsmart:Frontend=../EMSmart2.0-Client-Application \
  --Emsmart:Database=my-fixtures-local
```

The AppHost launches the API, workers, and migration projects from the selected backend. The Seeder, Audit Inbox, and dashboard assets come from the tooling checkout. Set `Emsmart:IdentityVerification` to an empty string to omit the optional TLO resources.

Billing Rules V2 is E2's in-repo worker under `src/BillingRules/` (not the retired external repo). Pass `--Emsmart:IncludeBillingRules=false` (or `./development/e2 up --no-billing-rules`) to omit `billing-rules-worker`, `migrate-billing-rules` and `seed-billing-rules-metadata`.

`run` exports `SkipMigrations=true`, so `api`, `worker-app`, `billing-rules-worker` and the Seeder rebuild in about 3s instead of 41s. The `migrate-*` resources always compile migrations. Pass `--with-migrations` to `run` (or `./development/e2 up --with-migrations`) to compile them into app builds too. Agents should use `./development/e2` for database setup, seeding and builds; see `.agents/skills/local-development/SKILL.md`.

## Database and AWS are separate choices

Local Postgres and Floci are the defaults. To select an existing remote database, set `Database:Mode` to `external` and store its connection string through normal .NET configuration:

```sh
cd development/aspire-prototype/AppHost
dotnet user-secrets set 'ConnectionStrings:database' 'Host=...;Port=5432;Database=...;Username=...;Password=...'
cd ../../..
./development/aspire-prototype/run --Database:Mode=external --Emsmart:IdentityVerification=
```

Use the standard Npgsql `Host`, `Port`, and `Database` keys. Local AWS queue names include the remote server and database identity. Password rotation does not rename queues. Remote databases need compatible E2 and Billing Rules schemas. Startup migrations and metadata seeding are disabled for every target.

Real AWS is selected separately with `--Aws:Mode=real`. Configure `Aws:Profile`, `Aws:Account`, `Aws:Region`, and `Aws:ResourcePrefix` for existing `emsmart-local-*` sandbox resources. This omits Floci. The optional synthetic TLO flow uses local dependencies, so disable it for external targets. Real AWS and remote-database connections have not been exercised in this trial.

## Dashboard

Open the login URL printed by Aspire. The dashboard uses port 15173; its telemetry and resource-service listeners use 19173 and 20173. Use its resource controls to stop, start, or restart apps. Ctrl+C stops the AppHost and its app processes; container data persists.

E2's existing trace/metric exporter points to Aspire. Existing Loki logging still points to Grafana. `EmsmartSettings.cs` translates E2's custom environment keys, queue URLs, and secret aliases; it contains no process management.
