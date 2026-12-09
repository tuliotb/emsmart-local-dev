# EMSmart local development

Run the EMSmart2.0 API, SQS workers, Audit Inbox, and fixture seeder locally with a single .NET 8 CLI (`e2`) and Docker Compose.

## Prerequisites

- Docker Desktop (or Docker Engine with Compose on Linux).
- **.NET 8 SDK** (same SDK E2 already uses; no .NET 10 or Aspire CLI required).
- Node 20 (matching `.nvmrc`) and Yarn only if you run the Angular frontend (`--frontend <path>`). Installing frontend packages requires a GitHub Packages `read:packages` token in `~/.npmrc` for `@ems-management-consultants/ui`, and `--frontend` requires frontend PR #4501 (`local-full-stack` config) until merged. Set `E2_NODE_BIN` if your default `node` on `PATH` is not Node 20.

## Set up

Clone this repo alongside `EMSmart2.0`. Until the local runtime hooks PR (#6092) merges into `master`:

- For standalone local dev, check out `chore/local-dev-runtime-hooks` in `EMSmart2.0` and run `git submodule update --init --recursive`.
- To test another open PR or feature branch locally, merge the hooks branch without committing (`git merge --no-commit --no-ff origin/chore/local-dev-runtime-hooks`) or cherry-pick it onto your branch, and drop it (`git merge --abort` / reset) before pushing.

Optional (recommended): put `e2` on your `PATH` so you can run it straight from any E2 worktree (`--backend` is auto-detected from your current directory):

```sh
# macOS / Linux
ln -s "$PWD/development/e2" ~/.local/bin/e2
```

On Windows, add `<repo>\development` to your user `PATH` so `e2` invokes `e2.cmd`.

If you previously ran `EMSmart2.0`'s older `development/local-development/docker-compose.yml` (LocalStack), stop `local-development-localstack-1` first so Floci can bind port `4566`. `e2 up` automatically recreates `local-development-otel-1` if it is missing Loki port `3100`.

### Shared Docker containers

This repo's compose file uses the same Docker project name (`local-development`), container names and host ports as `EMSmart2.0`'s own compose file, on purpose: `e2` replaces that setup instead of running beside it, which would need different ports. As a result:

- If you already have `local-development-db-1` or `local-development-cache-1` from the E2 repo, `e2 up` may recreate them with this repo's settings. Their volumes, and your existing databases, are kept.
- Scratch databases and the reusable `emsmart_tpl_*` template databases live in the same `local-development_db` volume as your usual local database. `e2 down --drop-db` drops the scratch database and keeps the template for faster future runs.

The first `e2 up` downloads about 3 GB of images (mostly `grafana/otel-lgtm`), so expect it to take several minutes. To do it ahead of time, run `docker compose -f development/local-development/docker-compose.yml pull`.

If you run commands from the tooling root instead, copy `dev.local.example.json` to `dev.local.json` and edit `backend` (and optionally `frontend` and `database`). Relative paths start at the tooling root.

## Run a workflow

From any E2 worktree (or using `./development/e2` / `.\development\e2.cmd` from the tooling root), pick a scratch database name ending in `-local`, `-dev`, `-test`, or `-tests` (never containing `prod`, `stage`, or `preprod`):

```sh
# Foreground (great for interactive development; Ctrl+C stops everything)
e2 up --db my-fixtures-local

# Detached (great for scripts and AI agents; returns once healthy)
e2 up --db my-fixtures-local --worker-queue encounter-import-queue --detach
e2 seed-schema --entity Encounter --json
e2 seed --db my-fixtures-local --spec-file fixture.json --json
e2 seed --db my-fixtures-local --scenario dev-default --json
curl --max-time 30 http://127.0.0.1:5001/_health/ready
e2 status
e2 worker encounter-advancement-queue
e2 down --drop-db
```

`e2 up` automatically starts missing Docker containers (Postgres, Redis, Floci, Grafana/Loki/Tempo), initializes the scratch database and Floci queues if missing (the first run for a new migration set builds a cached migration bundle once and takes ~2-3 minutes), pre-builds target projects (`--no-build` to skip), and starts `api` (`http://127.0.0.1:5001`) + `audit-inbox` (`http://127.0.0.1:5088`). Add `--with-billing-rules`, `--frontend <path>`, `--full`, `--no-audit`, `--feature <name>=<true|false>`, or `--env <KEY>=<VALUE>` as needed.

The API accepts loopback requests without a bearer token (request/response JSON is `snake_case`). Local Grafana is available at <http://localhost:3000> and Audit Inbox at <http://127.0.0.1:5088>. Open the frontend at <http://127.0.0.1:4200>, not `localhost:4200`: in local mode it deletes the login cookies on its host, and cookies ignore the port, so `localhost` would log out a normal `yarn start` session.

`e2 up` creates the worker's DynamoDB tables (`MessageControlTable`, `RunnerCheckpointTable`) in Floci. If a worker job failed before they existed, the worker delays the message for an hour, so trigger the job again.

### Known gaps

- **Exports** fail in the worker: `ExportRequestHandle` asks the admin portal for the user's permissions, which needs a secret that isn't provisioned locally.
- **History > Audit Log** in the app returns 502: `e2` points every external `BaseUrl` at a closed local port, including the audit log service. Use `e2 audit` or the Audit Inbox instead; it has the captured rows.

Inspect local evidence from the CLI:

- `e2 logs --service api` for structured, deduplicated Loki logs auto-scoped to the active stack's database and start time (add `--trace-id <id>`, `--grep <text>`, `-i`/`--ignore-case`, `--exclude <text>`, `--all-sessions`, or `--console` for raw process stdout/stderr).
- `e2 traces --service WebApi` (auto-scoped to active session and server spans; add `--grep <text>`, `--all-sessions`, `--all-spans`, or `--trace-id <id>` for spans with HTTP status and SQL previews).
- `e2 sql --db my-fixtures-local --query "SELECT id FROM encounter"` for a read-only Postgres query.
- `e2 audit --status` and `e2 audit --entity "Provider Profile" --id <id>` for captured Audit Inbox records.
- Add `--json` to any command for structured output.

See the [Seeder guide](tools/EMSmart.Seeder/README.md) for declarative fixture examples and the checked-in scenarios (`e2 seed-list`) and the [Audit Inbox guide](development/audit-inbox/README.md) for local audit capture details.

Point AI agents at [AGENTS.md](AGENTS.md) or [CLAUDE.md](CLAUDE.md) (and the [local-development skill](.agents/skills/local-development/SKILL.md)), and give them the scratch database name they may use. Keep `dev.local.json` local.
