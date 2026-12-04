# EMSmart local development

Run the EMSmart2.0 API, workers, and fixture tools against a local database. This checkout holds the tooling. Point it at the E2 checkout you want to run.

## Prerequisites

- Docker Desktop. On Linux, Docker Engine with the Compose plugin also works.
- .NET 8 SDK for the CLI, E2, and Seeder.
- .NET 10 SDK for Aspire 17.0.1 (run automatically through `dnx aspire.cli@17.0.1`, with no separate Aspire CLI install required) and Audit Inbox. See their `global.json` files for the pinned SDK and patch policy.
- Node 20 and Yarn only if you run the Angular frontend. Install its dependencies with `yarn install --frozen-lockfile` in the frontend checkout.

## Set up

Clone this repo alongside `EMSmart2.0`. Until the local runtime hooks PR merges into `master`, check out `chore/local-dev-runtime-hooks` in `EMSmart2.0`. Run `git submodule update --init --recursive` in that backend checkout.

From the tooling root, create the local settings file.

| Shell | Command |
| --- | --- |
| PowerShell | `Copy-Item dev.local.example.json dev.local.json` |
| CMD | `copy dev.local.example.json dev.local.json` |
| macOS/Linux | `cp dev.local.example.json dev.local.json` |

Edit `backend` and `frontend` to match your checkouts. Relative paths start at the tooling root. Set `database` to your scratch database name. Use `--backend <path>` and `--db <name>` to override the file for a command.

Start the shared containers from the tooling root.

```sh
docker compose -f development/local-development/docker-compose.yml up -d
```

## Run a workflow

The commands below use `./development/e2`. In PowerShell or CMD, use `.\development\e2.cmd` with the same arguments. Replace `my-fixtures-local` with your scratch database name (scratch names must end in `-local`, `-dev`, `-test`, or `-tests`, and never contain `prod`, `stage`, or `preprod`).

```sh
./development/e2 doctor --db my-fixtures-local
./development/e2 db-init --db my-fixtures-local
./development/e2 seed-schema --json
./development/e2 seed --db my-fixtures-local --recipe billing-baseline-default --json
./development/e2 build all
```

Use `seed-schema --entity <Name>` for a single entity and `seed-list` for the built-in scenarios. Use `--spec-file fixture.json` for your own fixture. See the [Seeder guide](tools/EMSmart.Seeder/README.md) for fixture examples.

Start the full stack with `./development/e2 up --db my-fixtures-local`. Use the sign-in URL printed by Aspire to open the dashboard at <http://localhost:15173>. Add `--no-frontend` to run without Angular. Ctrl+C stops a foreground run.

For a detached API smoke test (optionally with an SQS worker queue), run the following commands. `e2 up` pre-builds the target projects first so compile errors fail fast (pass `--no-build` to skip).

```sh
./development/e2 up --only api --worker-queue encounter-import-queue --db my-fixtures-local --detach
curl --max-time 30 http://127.0.0.1:5001/_health/ready
./development/e2 status
./development/e2 worker encounter-advancement-queue
./development/e2 down
./development/e2 db-drop --db my-fixtures-local --yes
```

Use `curl.exe` in Windows PowerShell. The API accepts loopback requests without a bearer token. The [Aspire guide](development/aspire-prototype/README.md) covers the dashboard actions.

Before stopping the stack, inspect local evidence:

- `e2 logs --service api` for structured, deduplicated Loki logs auto-scoped to the active stack's database and start time (add `--trace-id <id>`, `--grep <text>`, `--exclude <text>`, `--all-sessions`, or `--console` for raw Aspire stdout/stderr).
- `e2 traces --service WebApi` for Tempo traces and spans.
- `e2 sql --db my-fixtures-local --query "SELECT id FROM encounter"` for a read-only Postgres query.
- `e2 audit --status` and `e2 audit --entity Encounter --id <id>` for captured Audit Inbox records.
- Add `--json` to any command for structured output.

API-only mode sends traces to local Grafana Tempo by default. The full stack sends traces to the Aspire dashboard by default. Set `e2 up --otel aspire` or `e2 up --otel lgtm` to choose where traces go.

Point AI agents at [AGENTS.md](AGENTS.md) or [CLAUDE.md](CLAUDE.md) (and the [local-development skill](.agents/skills/local-development/SKILL.md)), and give them the scratch database name they may use. Keep `dev.local.json` local.
