# EMSmart Local Seeder

The EMSmart Local Seeder gives engineers a repeatable way to create useful development data without starting WebApi or manually assembling related database rows.

The normal workflow is intentionally simple:

> **Create a new local PostgreSQL database, mark it as safe for seeding, point the tool at it, choose a scenario, and run it.**

The Seeder applies pending EF Core migrations, builds the complete entity graph required by the selected scenario, commits it atomically, and writes a run report.

## Quick start

Set `backend` in the tooling root's `dev.local.json` or pass `--backend <path>` to each command. Use your own scratch database name ending in `-local`, `-dev`, `-test`, or `-tests` (never containing `prod`, `stage`, or `preprod`).

```sh
docker compose -f development/local-development/docker-compose.yml up -d
./development/e2 db-init --db my-fixtures-local
./development/e2 seed-list
./development/e2 seed-schema --json
./development/e2 seed-validate --spec-file fixture.json --json
./development/e2 seed --db my-fixtures-local --spec-file fixture.json --json
```

Use `.\development\e2.cmd` in PowerShell or CMD. Add `--dry-run` to the seed command to check a fixture before persisting it.

## Declarative fixtures

```json
{
  "key": "als-note",
  "encounters": [
    {
      "levelOfService": "ALS",
      "charges": [{ "hcpcs": "A0427", "quantity": 1 }],
      "notes": [{ "body": "Synthetic fixture note" }]
    }
  ]
}
```

Keep `key` at most 22 characters. `upsert` reuses existing encounters with the same seed identity. `--mode reset-scenario --yes` removes encounters belonging to the spec and seeds replacements. Shared lookup data is reused. Use `entities` for extra EF model rows and `linkTo` to attach them to encounters or earlier rows. Supply a mapped unique key or a name for generic rows you expect to reuse. E2 has no note pin field. `isPinned` records a `seed-note-pin-<id>` encounter tag.

JSON reports contain numeric IDs under `entities`, encounter upsert counts under `inserted` and `reused`, and EF insert counts by entity type under `created`. Dry-run IDs are provisional. Set `EMSEEDER_API_URL` or `EMSEEDER_UI_URL` when using custom local endpoints.

For the direct `dotnet` commands below, set the `EmsmartBackendRoot` environment variable to the absolute backend path or pass `-p:EmsmartBackendRoot=/path/to/backend` to builds and tests. The `e2` commands already pass the selected backend path. With `-p:SkipMigrations=true`, the target must have EF migration history. A dry run uses the existing schema and rolls back the fixture transaction.

## Five-minute setup

### Prerequisites

- .NET 8 SDK
- Docker with Docker Compose
- Submodules initialized in the E2 backend checkout:

```bash
git submodule update --init --recursive
```

### 1. Create a clean local database

From the repository root, start the existing PostgreSQL container:

```bash
docker compose -f development/local-development/docker-compose.yml up -d db
```

Create a database dedicated to local development:

```bash
docker compose -f development/local-development/docker-compose.yml \
  exec db psql -U postgres -d postgres \
  -c 'CREATE DATABASE "my-fixtures-local";'
```

The Seeder requires an explicit database-scoped safety marker. Set it once after creating the database:

```bash
docker compose -f development/local-development/docker-compose.yml \
  exec db psql -U postgres -d postgres \
  -c "ALTER DATABASE \"my-fixtures-local\" SET emsmart.seeder_target = 'local-v1';"
```

If the database already exists, skip the `CREATE DATABASE` command and only verify that the marker is present.

### 2. Point the Seeder at the database

Set the connection string in your current shell:

```bash
export EMSEEDER_CONNECTION='Host=localhost;Port=5433;Database=my-fixtures-local;Username=postgres;Password=root123'
```

`EMSEEDER_CONNECTION` is preferred because a command-line connection string can be exposed in shell history or process metadata.

Connection strings resolve in this order:

1. `--connection-string` or a positional CLI connection string
2. `EMSEEDER_CONNECTION`
3. `appsettings.Development.json`
4. `appsettings.json`

### 3. Choose and run a scenario

Discover what is available:

```bash
dotnet run --project tools/EMSmart.Seeder -- list
dotnet run --project tools/EMSmart.Seeder -- describe realistic-population
```

Run the scenario:

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --scenario realistic-population \
  --mode upsert \
  --seed 12345 \
  --param:encounterCount=25
```

That is the complete setup loop. The Seeder displays the target database, applies pending migrations, executes the scenario, and prints the generated encounter keys and report path.

### Use the local web launcher

Start the localhost-only UI:

```bash
dotnet run --project tools/EMSmart.Seeder -- ui --port 5111
```

Open `http://127.0.0.1:5111`, paste the marked local database connection string, choose a scenario, set the faker seed and declared parameters, then select **Run migrations + seed**. The timing panel reports:

- Live browser elapsed time
- EF Core migration time
- Scenario seeding time
- Total server time

The web launcher uses the same database guard, connected safety-marker check, parameter validator, destructive-mode approval, and `SeedScenarioRunner` as the CLI. It binds only to `127.0.0.1`, accepts run requests only from its exact origin with a per-process CSRF token, and does not start WebApi or other application infrastructure.

<details>
<summary><strong>Check your understanding: why does a new database need a marker?</strong></summary>

A local-looking database name is not enough proof that a target is safe. The database-scoped `emsmart.seeder_target=local-v1` marker provides a second, connected check before any scenario transaction starts.
</details>

## Common engineer workflows

### Start with a realistic local population

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --scenario realistic-population \
  --mode upsert \
  --seed 12345 \
  --param:encounterCount=50 \
  --param:useReferenceData=true
```

Use the same seed again to reproduce or reuse the same deterministic data.

### Seed a known workflow from a checked-in recipe

Recipes capture reviewed defaults so engineers do not need to remember every parameter:

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --recipe tools/EMSmart.Seeder/Recipes/workflows/credit-posting-default.json
```

Override only what is different for the current task:

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --recipe tools/EMSmart.Seeder/Recipes/workflows/credit-posting-default.json \
  --param:encounterCount=5
```

### Recreate only one scenario's data

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --scenario encounter-advancement \
  --mode reset-scenario
```

`reset-scenario` asks for confirmation and deletes only data owned by that scenario. For a non-interactive local script, add `--yes`.

To clear all local encounters, patients, and dependent business data while keeping migrations and reference data:

```sh
dotnet run --project tools/EMSmart.Seeder -- clean
```

To recreate the local Docker database, apply the E2 and Billing Rules migrations, and seed the default baseline:

```sh
dotnet run --project tools/EMSmart.Seeder -- rebuild
```

These commands require confirmation and only accept the marked local Docker Postgres instance on port 5433. Rebuild disconnects local database clients before replacing the database. Add `--yes` for dashboard or other non-interactive use.

There is no whole-database wipe command.

### Run the published tool outside the repository

```bash
dotnet publish tools/EMSmart.Seeder/EMSmart.Seeder.csproj \
  -o artifacts/emsmart-seeder

./artifacts/emsmart-seeder/EMSmart.Seeder list
./artifacts/emsmart-seeder/EMSmart.Seeder run \
  --scenario post-track-change-rule \
  --mode upsert \
  --seed 12345
```

Curated reference data is included in the publish output. Raw `stage-current` exports are deliberately excluded. Reports remain relative to the directory from which the executable is launched.

## Available scenarios

Run `list` for the current catalog and `describe <name>` for the exact parameters and supported modes of a scenario.

| Scenario | Best used for |
| --- | --- |
| `basic` | Shared reference data such as payors, providers, diagnoses, charges, tracks, and steps. |
| `realistic-population` | General local development with coherent patients, coverages, charges, diagnoses, and workflow state. |
| `billing-rules` (`billing-baseline`) | Post-approval, post-creation, and post-eligibility Billing Rules development. |
| `post-track-change-rule` | Post-track-change Billing Rules behavior. |
| `medicare-payor-state-rule` (`payor-state`) | Medicare payor/provider state mismatch rules. |
| `hcpcs-et-rule` | HCPCS ET rule behavior. |
| `bls-als-rule` | BLS/ALS level-of-service rules. |
| `credit-posting` | Posted charges and partial-credit workflows. |
| `encounter-advancement` | Deterministic track and step advancement workflows. |

## How it works

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
flowchart LR
    Engineer[Engineer] --> CLI[Seeder CLI]
    CLI --> Catalog[Scenario Registry]
    Catalog --> Runner[Scenario Runner]
    Runner --> Guard[Local DB Guard]
    Guard --> Migration[EF Core Migrations]
    Migration --> Transaction[Scenario Transaction]
    Transaction --> Scenario[Selected Scenario]
    Scenario --> Builders[Entity Builders]
    Builders --> Database[(Local PostgreSQL)]
    Transaction --> Report[JSON Run Report]
```

### The CLI is the supported entry point

`tools/EMSmart.Seeder/Program.cs` owns the developer-facing sequence:

1. Parse `list`, `describe`, or `run`.
2. Load and merge a recipe when supplied.
3. Validate the scenario, mode, and typed parameters before database work.
4. Resolve and statically validate the connection string.
5. Connect and verify the database-scoped marker.
6. Apply pending EF Core migrations.
7. Construct `BuilderContext`, `SeedScenarioRegistry`, and `SeedScenarioRunner`.
8. Run the selected scenario and write its report.

The tool creates `ApplicationDbContext` directly. It does not boot WebApi, Redis, SignalR, LocalStack, queues, or other application infrastructure.

### The registry is the catalog

`tools/EMSmart.Seeder/SeedData/Registry/SeedScenarioRegistry.cs` is the single catalog of:

- Stable scenario names and aliases
- Human-readable descriptions
- Typed parameters and defaults
- Supported run modes
- Scenario factories

This is why adding one registration automatically makes a scenario visible to both `list` and `describe`, recipe validation, CLI parameter validation, and runtime resolution.

### Scenarios describe business states

A scenario creates a recognizable state an engineer needs, such as:

- An encounter ready for credit posting
- A Medicare payor/provider state mismatch
- An encounter positioned at the first step of a deterministic track
- A realistic population distributed across curated reference data

Scenarios coordinate builders and dependencies. They should express **why the data exists**, while builders contain the reusable mechanics for constructing valid entities.

### Builders create valid entity graphs

Builders live under `tools/EMSmart.Seeder/SeedData/Builders/`. They provide valid defaults and fluent methods such as `WithProvider(...)`, `WithPatient(...)`, or `WithTrack(...)`.

`BuilderContext` provides the shared run state:

- A deterministic `Bogus.Faker` and `Random` based on `--seed`
- Created-entity tracking and metrics
- Cache → database → create lookup helpers
- Idempotent `GetOrCreateSingle` and `GetOrCreateMultiple` helpers
- Cancellation propagation

Before extending a builder, read [`SEED_DATA_V2_BUILDER_GUIDE.md`](SeedData/SEED_DATA_V2_BUILDER_GUIDE.md).

### The runner is the safety and transaction boundary

Every scenario must execute through `SeedScenarioRunner`. The runner:

- Revalidates the target as guarded PostgreSQL
- Requires a clean `DbContext`
- Rejects nested or ambient transactions
- Opens and owns one transaction for the scenario
- Commits only a successful scenario report
- Rolls back failures and cancellation
- Clears tracked and cached state after rollback
- Reports only the entities and metrics created by that scenario run

Do not call a scenario's `RunAsync` directly from production code, tests, or scripts. Doing so bypasses the common safety and transaction boundary and is explicitly rejected by `SeedScenarioExecution`.

<details>
<summary><strong>Check your understanding: what belongs in a scenario instead of a builder?</strong></summary>

A **scenario** describes a business state and coordinates multiple entities. A **builder** encapsulates valid construction of one entity type and reusable fluent customization.
</details>

## Determinism and run modes

### `upsert` — the everyday default

Use `upsert` while iterating on a feature. Deterministic scenarios reuse scenario-owned data for the same seed instead of creating logical duplicates.

```bash
dotnet run --project tools/EMSmart.Seeder -- run \
  --scenario credit-posting \
  --mode upsert \
  --seed 34567
```

### `append` — create another independent set

Use `append` when you need additional records. Supporting scenarios incorporate the unique run key into their natural keys.

### `reset-scenario` — clean and rebuild one owned data set

Use `reset-scenario` when a clean copy of a scenario is required. A scenario may support this mode only when it has a narrow ownership marker, such as a dedicated seed-identity prefix, and can delete only its own rows.

### Deterministic data rules

- Use `BuilderContext.Faker`, builder `Faker`, or `BuilderContext.Random`; do not create an unseeded `Faker` inside a deterministic scenario.
- Use stable natural keys for `upsert`.
- Use `SeedRunContext.RunKey` only for `append` uniqueness.
- Store scenario ownership in `Encounter.LegacyAccountId` with `LegacySystem = "EMSmart.Seeder"` and an explicit seed-identity prefix such as `SEED-EA-`.
- Generate every user-facing `Encounter.EncounterNumber` through `EncounterNumberGenerator` so it uses the canonical `YY-E######` shape, for example `24-E323423`.
- Running the same scenario in `upsert` mode with the same seed should produce the same logical data.

## Parameters, recipes, and reference data

### Parameters

Scenario parameters are declared in the registry with a name, type, default, description, and required flag. The CLI accepts overrides in either form:

```bash
--param:encounterCount=25
--param:encounterCount 25
```

Unknown, duplicate, malformed, or incorrectly typed parameters are rejected before the tool connects to PostgreSQL. The combined effective value of all `*Count` parameters cannot exceed 1,000 encounters.

### Recipes

A recipe is the lowest-friction way to share a useful scenario configuration. Recipes live under `tools/EMSmart.Seeder/Recipes/` and must not contain secrets or machine-specific connection strings.

```json
{
  "name": "my-workflow-default",
  "description": "Creates the local state needed to develop My Workflow.",
  "scenario": "my-workflow",
  "mode": "upsert",
  "fakerSeed": 12345,
  "tenant": "EMS|MC",
  "parameters": {
    "encounterCount": 3
  }
}
```

If an existing scenario already creates the right business state, add a recipe instead of creating another scenario.

### Curated reference data

Every registered scenario accepts the common reference-data parameters:

| Parameter | Purpose |
| --- | --- |
| `referenceDataProfile` | Imports a named curated profile, such as `local-default`. |
| `useReferenceData` | Shortcut for `referenceDataProfile=local-default`. |
| `geographicDistribution` | Uses curated geographic residence profiles where the scenario supports it. |

Checked-in local defaults live under `tools/EMSmart.Seeder/reference-data/local-default-v1/`. Exported stage data is source material only and must not be committed as a curated bundle.

### Refreshing the curated reference data

Most engineers never need this. The checked-in `local-default-v1` bundle is maintained by exporting reviewed reference tables from a dev or stage database with `tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py`, then curating that export into a new versioned bundle.

The script is deliberately fail-closed:

- Only tables and columns explicitly listed in its `EXPORT_TABLES` config are exported — never `SELECT *`.
- Table and column names matching PHI/PII-risk patterns are blocked unless the script contains a reviewed exception.
- Only `dev` and `stage` source environments are accepted; production is always refused.
- The database session runs in a read-only transaction, and every exported row is scanned for sensitive values.

```bash
python -m pip install "psycopg[binary]"

python tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py \
  --connection-string "$REFDATA_STAGE_CONNECTION" \
  --source-environment stage \
  --output tools/EMSmart.Seeder/reference-data/stage-current \
  --overwrite
```

The output lands in `reference-data/stage-current/`, which is gitignored. Review it, copy the reviewed files into a new `local-default-v<n>/` bundle with a matching profile file, and commit only the curated bundle.

## Add a new scenario

Use this path when no existing scenario or recipe can represent the business state you need.

### 1. Define the outcome and ownership boundary

Before writing code, identify:

- The exact state an engineer needs to observe
- The smallest entity graph that represents it
- A stable scenario name
- Deterministic natural keys for `upsert`
- A unique run-key strategy for `append`, if supported
- A narrow ownership marker for cleanup, if `reset-scenario` is supported

If safe, scenario-owned cleanup cannot be expressed, do not advertise `ResetScenario`.

### 2. Reuse builders and baseline data

Create the scenario under:

```text
tools/EMSmart.Seeder/SeedData/Scenarios/
```

Use existing builders and `BuilderContext.GetOrCreate...` helpers. Call `BasicDataHelper.EnsureAsync(...)` when the scenario depends on the common baseline.

A good reference implementation is [`BasicDataScenario.cs`](SeedData/Scenarios/BasicDataScenario.cs) or [`RealisticPopulationScenario.cs`](SeedData/Scenarios/RealisticPopulationScenario.cs). They demonstrate baseline reuse, deterministic seeding, and execution through the shared lifecycle.

The important lifecycle shape is:

```csharp
async Task<SeedRunReport> ISeedScenario.RunAsync(
    SeedRunContext context,
    CancellationToken cancellationToken)
{
    return await SeedScenarioExecution.RunAsync("my-workflow", context, async () =>
    {
        if (context.Mode == SeedRunMode.ResetScenario)
        {
            await CleanupOwnedDataAsync(context, cancellationToken);
        }

        await BasicDataHelper.EnsureAsync(context, cancellationToken);

        var runKey = context.Mode == SeedRunMode.Append
            ? context.RunKey
            : context.FakerSeed.ToString();

        // Coordinate builders here using deterministic natural keys.
        await BuildWorkflowAsync(context, runKey, cancellationToken);
    });
}
```

`SeedScenarioExecution` creates the scenario report. `SeedScenarioRunner` owns the transaction; the scenario must not open or commit one itself.

### 3. Register the scenario

Add one registration to `SeedScenarioRegistry`:

```csharp
Register(
    "my-workflow",
    "Local data for My Workflow development.",
    new[]
    {
        new SeedParameterDefinition(
            "encounterCount",
            "int",
            3,
            "Number of workflow encounters to create.",
            false)
    },
    new[] { "Upsert", "Append", "ResetScenario" },
    context => new MyWorkflowScenario(context));
```

Register an alias only when engineers already use another established name.

### 4. Add a recipe for the common case

Put the reviewed defaults in `tools/EMSmart.Seeder/Recipes/<area>/`. The scenario remains flexible; the recipe gives the team a one-command path.

### 5. Test the extension at the right boundaries

At minimum, verify:

- The registry lists and describes the scenario.
- Unknown, malformed, and out-of-range parameters fail before database access.
- `upsert` reruns without logical duplicates.
- `append` creates a distinct data set when supported.
- `reset-scenario` deletes only scenario-owned rows when supported.
- A mid-scenario failure rolls back all scenario changes.
- Generated data satisfies EF Core and PostgreSQL constraints.

Use the patterns in `tests/Seeder.IntegrationTests/`, especially:

- `ScenarioCatalogRecipeValidationTests.cs`
- `SeedScenarioRunnerTransactionTests.cs`
- `SeederDatabaseIntegrationTests.cs`
- `SeederSafetyRegressionTests.cs`

### 6. Verify the engineer experience

```bash
dotnet run --project tools/EMSmart.Seeder -- list
dotnet run --project tools/EMSmart.Seeder -- describe my-workflow
dotnet run --project tools/EMSmart.Seeder -- run \
  --scenario my-workflow \
  --mode upsert \
  --seed 12345
dotnet test tests/Seeder.IntegrationTests/ --verbosity minimal
```

If another engineer cannot discover and run the new scenario from these commands, the extension is not finished.

<details>
<summary><strong>Check your understanding: when should you add only a recipe?</strong></summary>

Add only a **recipe** when an existing scenario already creates the required business state and the team merely needs shared parameter values and a stable seed.
</details>

## Safety model

The Seeder is local-only by design. There is no bypass flag.

### Static connection-string check

The host must be one of:

- `localhost`
- `127.0.0.1`
- `::1`
- `host.docker.internal`
- `postgres`
- `postgres.local`
- `ems-postgres`
- `ems-localstack-postgres`

Database names containing `prod`, `production`, `stage`, `staging`, or `preprod` are always rejected. Other names must be exactly `ems-dev`, `ems-local`, or `emsmart-seeder-tests`, or end with `-dev`, `-local`, `-test`, or `-tests`.

### Connected database check

After connecting, the tool requires:

```sql
ALTER DATABASE <database_name> SET emsmart.seeder_target = 'local-v1';
```

Both checks run before the scenario transaction. A tunnel, proxy, misleading database name, or missing marker does not bypass the guard.

### Transaction behavior

Migrations run before and outside the scenario transaction. Each scenario then owns one atomic transaction:

- Success → commit
- Failed report → rollback
- Exception → rollback
- Ctrl+C → cancellation and rollback

For the default baseline, `basic` and `billing-rules` are separate scenario transactions. If `basic` commits and `billing-rules` fails, only the latter is rolled back.

## Reports and exit codes

Successful scenario executions write JSON under `artifacts/seeder-runs/`. Reports include the scenario, recipe, mode, seed, tenant, target database, timestamps, created entity counts, generated natural keys, metrics, and warnings.

Failures before scenario execution are printed to stderr and do not create a report.

| Exit code | Meaning |
| --- | --- |
| `0` | Run succeeded. |
| `1` | Validation, connection, guard, migration, execution, or cancellation failure. |
| `2` | `reset-scenario` confirmation was declined or unavailable. |

## Troubleshooting

| Symptom | Resolution |
| --- | --- |
| No connection string | Set `EMSEEDER_CONNECTION` in the current shell. |
| Database name or host rejected | Use a guarded local PostgreSQL target and an approved `-local`, `-dev`, or `-test` database name. |
| Missing `emsmart.seeder_target=local-v1` | Run the `ALTER DATABASE` command from the setup section, then retry. |
| Unknown parameter | Run `describe <scenario>` and use the exact listed name. |
| Invalid parameter type | Match the parameter's declared `int`, `bool`, or `string` type. |
| Combined encounter count exceeds 1,000 | Reduce the effective `*Count` values. `post-track-change-rule` creates three buckets, so its maximum `encounterCount` is 333. |
| Reset exits with code 2 | Confirm interactively or pass `--yes` for a non-interactive local run. |
| Npgsql enum error after migration | Close external connections and rerun; the CLI reloads PostgreSQL types after migrations. |
| Docker-backed tests fail | Verify the Docker daemon is running. |

## Validation commands

```bash
dotnet build tools/EMSmart.Seeder/EMSmart.Seeder.csproj --verbosity minimal
dotnet run --project tools/EMSmart.Seeder -- --help
dotnet run --project tools/EMSmart.Seeder -- list
dotnet run --project tools/EMSmart.Seeder -- describe post-track-change-rule
dotnet test tests/Seeder.IntegrationTests/ --verbosity minimal
```
