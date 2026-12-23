# EMSmart local development toolkit

`e2` is a command-line tool that runs EMSmart2.0 (E2) on your machine. It builds your local code and starts supporting services with Docker Compose.

## What you can do

- **Run E2 locally.** Start the frontend, API, background workers, and Billing Rules with one command.
- **Seed test data.** Use built-in scenarios or create custom encounters with payors, payments, and denials.
- **Emulate AWS.** Run S3, SQS, DynamoDB, and Secrets Manager locally without connecting to AWS.
- **Set up a database.** Create a dedicated PostgreSQL database and apply migrations automatically.
- **Search logs and traces.** Find API and worker errors or follow a request down to its SQL queries.
- **View audit logs.** Filter the Audit Inbox by record, user, or field to compare old and new values.
- **AI agent support.** Agents can start E2, seed scenarios, and inspect logs and data through the CLI.

## How the services connect

Dashed arrows show what the CLI can start. Solid arrows show how data moves.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/local-stack-dark.png">
  <img src="docs/local-stack-light.png" alt="The Angular frontend calls the E2 API, which shares a local PostgreSQL database with the Seeder, uses Redis, sends logs and traces to Grafana, and publishes SQS messages for workers and the Audit Inbox.">
</picture>

To follow a single workflow, open [docs/local-stack.html](docs/local-stack.html) in a browser from your checkout. Select **Audit a change**, for example, to see how an edit reaches the Audit Inbox.

## Using E2 with an AI agent

### One-time setup

Open your `EMSmart2.0` backend checkout in your coding agent and paste this prompt.

```text
Clone https://github.com/tuliotb/emsmart-local-dev alongside this repo
if it's missing. Follow its README to check prerequisites and add e2
to my PATH. Verify that e2 --help works in a new terminal.
```

### Day-to-day prompts

Pick a prompt and give your agent a scratch database name it can use, such as `review-local`. For a PR or ticket, include the link.

**Review a pull request**

```text
Review this PR against the ticket. What else could this change break?
Use local E2 to test the cases you're worried about. Tell me what you
tried and how to reproduce anything you found.
```

**Test an implementation with different inputs**

```text
Try the provider charge price upload locally with a valid spreadsheet,
one with a bad row in the middle, and the same file uploaded twice.
What did the UI report and what actually made it into Postgres each time?
```

**Verify a fix before opening a PR**

```text
Can you reproduce the bug from this ticket on master, then run the
same scenario on my branch with the same test data? Show me the
before and after, including anything that still fails.
```

**Set up the UI so I can try it myself**

```text
Run my backend and frontend branches together. Look at what changed
and use the Seeder to create a few cases I can click through.
Leave it running and send me a link to each case with a quick note
on what to try and what I should see.
```

The [local development skill](.agents/skills/local-development/SKILL.md) and [agent instructions](AGENTS.md) cover the commands and database safeguards.

## Manual setup

### Prerequisites

- Docker Desktop (or Docker Engine with Compose on Linux).
- **.NET 8 SDK**, the same SDK E2 already uses.
- Node 20 (matching `.nvmrc`) and Yarn only if you run the Angular frontend (`--frontend <path>`). Installing frontend packages requires a GitHub Packages `read:packages` token in `~/.npmrc` for `@ems-management-consultants/ui`. Set `E2_NODE_BIN` if your default `node` on `PATH` is not Node 20.

### Configure the CLI

Clone this repo alongside `EMSmart2.0`. The backend and Angular frontend both include local mode on `master`. In your backend worktree, run `git submodule update --init --recursive`.

To run `e2` from any backend worktree, add it to your `PATH` from the tooling root. It detects the backend from your current directory.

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

If you run commands from the tooling root instead, copy `dev.local.example.json` to `dev.local.json` and edit `backend` (and optionally `frontend` and `database`). Relative paths start at the tooling root. Keep `dev.local.json` out of Git.

## Run a workflow

From any E2 worktree (or using `./development/e2` / `.\development\e2.cmd` from the tooling root), pick a scratch database name ending in `-local`, `-dev`, `-test`, or `-tests` (never containing `prod`, `stage`, or `preprod`):

```sh
# Start in the background and wait for the API and worker to be ready.
e2 up --db my-fixtures-local --worker-queue encounter-import-queue --detach
e2 seed-schema --entity Encounter --json
e2 seed --db my-fixtures-local --scenario dev-default --json
curl --max-time 30 http://127.0.0.1:5001/_health/ready
e2 status
e2 worker encounter-advancement-queue
e2 down --drop-db
```

### Workflow options

- **Frontend** — Add `--frontend <path-to-frontend-worktree>` to `e2 up`.
- **Custom data** — List built-in scenarios with `e2 seed-list` or replace `--scenario dev-default` with `--spec-file fixture.json`. The [Seeder guide](tools/EMSmart.Seeder/README.md) includes an example.
- **Interactive use** — Omit `--detach` and press Ctrl+C to stop the stack.

`e2 up` automatically starts missing Docker containers (Postgres, Redis, Floci, Grafana/Loki/Tempo), initializes the scratch database and Floci queues if missing (the first run for a new migration set builds a cached migration bundle once and takes ~2-3 minutes), pre-builds target projects (`--no-build` to skip), and starts `api` (`http://127.0.0.1:5001`) + `audit-inbox` (`http://127.0.0.1:5088`). Add `--with-billing-rules`, `--full`, `--no-audit`, `--feature <name>=<true|false>`, or `--env <KEY>=<VALUE>` as needed.

The API accepts loopback requests without a bearer token (request/response JSON is `snake_case`). Local Grafana is available at <http://localhost:3000> and Audit Inbox at <http://127.0.0.1:5088>. Open the frontend at <http://127.0.0.1:4200>, not `localhost:4200`: in local mode it deletes the login cookies on its host, and cookies ignore the port, so `localhost` would log out a normal `yarn start` session.

`e2 up` creates the worker's DynamoDB tables (`MessageControlTable`, `RunnerCheckpointTable`) in Floci. If a worker job failed before they existed, the worker delays the message for an hour, so trigger the job again.

## Inspect logs, traces, data, and audit records

- `e2 logs --service api` for structured, deduplicated Loki logs auto-scoped to the active stack's database and start time (add `--trace-id <id>`, `--grep <text>`, `-i`/`--ignore-case`, `--exclude <text>`, `--all-sessions`, or `--console` for raw process stdout/stderr).
- `e2 traces --service WebApi` (auto-scoped to active session and server spans; add `--grep <text>`, `--all-sessions`, `--all-spans`, or `--trace-id <id>` for spans with HTTP status and SQL previews).
- `e2 sql --db my-fixtures-local --query "SELECT id FROM encounter"` for a read-only Postgres query.
- `e2 audit --status` and `e2 audit --entity "Provider Profile" --id <id>` for captured Audit Inbox records.
- Add `--json` to any command for structured output.

See the [Audit Inbox guide](development/audit-inbox/README.md) for details on local audit capture.

## Known gaps

- **Exports** fail in the worker: `ExportRequestHandle` asks the admin portal for the user's permissions, which needs a secret that isn't provisioned locally.
- **History > Audit Log** in the app returns 502: `e2` points every external `BaseUrl` at a closed local port, including the audit log service. Use `e2 audit` or the Audit Inbox instead; it has the captured rows.
