# EMSmart Local Seeder

The Seeder creates development data in a local E2 database from a JSON spec. It reads E2's EF model, so it fills required columns and parent rows itself. A spec only names the rows and values the fixture cares about.

Each run:

1. Checks that the target is a local scratch database with the `local-v1` marker.
2. Applies pending EF migrations (skipped in a dry run).
3. Ensures the baseline lookups: response types, levels of service, the Standard track and its steps, payor types, payors, HCPCS codes, diagnoses and similar tables.
4. Seeds the spec's providers, payors, patients, encounters and extra entities.
5. Commits once, or rolls back on a dry run or any error, then writes a report.

## Quick start

Set `backend` in the tooling root's `dev.local.json` or pass `--backend <path>`. Use a database name ending in `-local`, `-dev`, `-test` or `-tests` that never contains `prod`, `stage` or `preprod`.

```sh
./development/e2 db-init --db my-fixtures-local
./development/e2 seed-list
./development/e2 seed --db my-fixtures-local --scenario dev-default --json
./development/e2 seed-schema --entity Encounter --json
./development/e2 seed-validate --spec-file fixture.json --json
./development/e2 seed --db my-fixtures-local --spec-file fixture.json --dry-run --json
```

Use `.\development\e2.cmd` in PowerShell or CMD. `e2 db-init` creates the database and sets the marker.

## Built-in scenarios

Checked-in specs live in `scenarios/*.json`. A Seeder built from this repository reads that folder directly, so a new or edited scenario shows up in `seed-list`, `seed-validate` and `seed` without a rebuild. A Seeder copied elsewhere reads the `scenarios` folder next to its build. Pass a file name or a spec key to `--scenario`.

| Scenario | Key | Contents |
| --- | --- | --- |
| `basic` | `basic` | One provider and the Medicare payor; no encounters. |
| `dev-default` | `dev` | Two providers and 10 encounters across New, Pending, Approved, On_Hold and Closed, with charges, payments, denials and notes. |
| `billing-workflow` | `billwf` | Two-payor, pending, partially paid, denied and self-pay encounters. |
| `mileage-reconciliation` | `mile` | A pending 12.7-mile charge on `WHOLE MILES PLAN` (rejects fractional miles, so E2 rounds it on save) and a posted 12.7-mile charge on `FRAC MILES PLAN` (accepts them, for testing a payor change to `WHOLE MILES PLAN`). |

To add one, write `scenarios/<name>.json` with a `key` and a `description`. Keep each `key` plus encounter key at most 13 characters so `--mode append` fits. `BuiltInScenariosTests` validates, seeds, reseeds and appends every file, so a new scenario is tested automatically.

## Spec format

```json
{
  "key": "als-note",
  "description": "Optional; shown by list.",
  "provider": { "name": "Capital City EMS", "state": "NC", "properties": { "isAcceptingMileageOnlyCharges": true } },
  "payor": { "name": "WHOLE MILES PLAN", "alias": "Commercial", "properties": { "isFractionalMileageAccepted": false } },
  "encounters": [
    {
      "key": "a",
      "status": "Approved",
      "levelOfService": "ALS",
      "dateOfService": "2026-01-05",
      "mileage": 12.7,
      "chiefComplaint": "Chest pain",
      "patient": { "firstName": "Ada", "lastName": "Lovelace", "age": 70, "gender": "Female" },
      "payors": [{ "alias": "Medicare" }, { "name": "WHOLE MILES PLAN" }],
      "diagnoses": ["R07.9"],
      "notes": [{ "body": "Synthetic fixture note", "category": "Billing", "isPinned": true }],
      "charges": [
        { "key": "base", "hcpcs": "A0427", "unitPrice": 650.00 },
        { "key": "miles", "hcpcs": "A0425", "quantity": 12.7, "unitPrice": 12.50 }
      ],
      "credits": [
        { "amount": 400.00, "type": "Payment", "chargeKey": "base" },
        { "amount": 50.00, "type": "Denial", "chargeKey": "base", "denialCodes": ["CO45"] }
      ]
    }
  ]
}
```

- Spec JSON is `camelCase`. Run `seed-schema` (or the Seeder's `schema`) for every field, enum value and default.
- `key` is at most 22 characters. Each encounter's identity `SEED-SPEC-<key>:<encounterKey>` is at most 32 characters, so `key` plus `encounterKey` is at most 21. `--mode append` adds an 8-character suffix, so a spec you append needs `key` plus `encounterKey` of at most 13.
- `levelOfService` is BLS, ALS, ALS2 or SCT. `status` is an E2 `EncounterStatus`. Charge and credit `status` defaults to Pending on a New encounter and Posted otherwise, as in E2.
- Every encounter gets an origin (the patient's residence), a destination hospital, transport reason A and assignment acceptance, and every patient gets a responsible party (themselves, or a parent for a minor). An Approved encounter also gets an approval time and, when the spec leaves them out, 5 loaded miles, diagnosis R69 and a base-rate charge for its level of service. Together these satisfy E2's Approved validator, so the encounter saves through `PUT /v1/encounters`.
- `payor.alias` is a payor type: `SelfPay` (or `Self-Pay`), `Medicare`, `Medicaid` or `Commercial`. Without a `name`, it picks that type's baseline payor.
- `provider.properties`, `payor.properties` and encounter `properties` set mapped EF columns. `provider.properties` and `payor.properties` apply on creation and when an existing row is reused; encounter `properties` apply when the encounter is created (use `--mode reset-scenario` to recreate encounters with changed fields).
- `entities` adds rows of any EF entity. `linkTo` is either an earlier key (`"provider"`, an encounter key, `"<encounterKey>.provider|payor|patient"`, or an earlier entity key) or a map of foreign keys to keys:

```json
{
  "key": "extra-rows",
  "entities": [
    { "key": "urgent", "type": "LocationType", "values": { "Name": "Urgent Care", "DefaultModifier": "P", "IsEnabled": true } },
    { "type": "Location", "linkTo": { "LocationTypeId": "urgent" }, "values": { "Name": "Seed Urgent Care", "PhysicalCity": "Raleigh", "IsEnabled": true } }
  ]
}
```

E2 has no note pin field. `isPinned` records a `seed-note-pin-<id>` encounter tag.

## Modes

- `upsert` (default) reuses encounters whose identity already exists and creates the rest.
- `append` creates a new copy of every encounter, with a suffix on the identity. Generic `entities` that match an existing row (by a unique key, a unique index or a name) are reused as-is without overwriting their columns, so only rows linked to the new encounters are added.
- `reset-scenario` deletes every encounter the spec owns, including appended copies and orphaned patients, then seeds again. It asks for confirmation unless you pass `--yes`.

`--seed <number>` fixes the clock and generated values. Runs of the same spec take a Postgres advisory lock, so parallel runs do not duplicate rows. Shared lookups are always reused.

## Reports

`--json` prints one report to stdout. Check `succeeded` and `persisted`. `entities` holds IDs and URLs, and `entities.createdIds` groups new IDs by entity type. `inserted` and `reused` count encounters, and `created` counts inserts by entity type. Dry-run IDs are provisional. Set `EMSEEDER_API_URL` or `EMSEEDER_UI_URL` for custom local endpoints. Without `--json`, the report is written under `artifacts/seeder-runs/`.

## Running the Seeder directly

`e2` passes the backend path for you. With `dotnet`, set `EmsmartBackendRoot` or pass `-p:EmsmartBackendRoot=/path/to/backend`:

```sh
export EMSEEDER_CONNECTION='Host=localhost;Port=5433;Database=my-fixtures-local;Username=postgres;Password=root123'
dotnet run --project tools/EMSmart.Seeder -p:EmsmartBackendRoot=/path/to/backend -- run --scenario dev-default
```

The connection string comes from `--connection-string`, then `EMSEEDER_CONNECTION`, then `appsettings.Development.json` and `appsettings.json`. Prefer the environment variable, because command-line values can show up in shell history. A database you created yourself needs the marker:

```sql
ALTER DATABASE "my-fixtures-local" SET emsmart.seeder_target = 'local-v1';
```

`clean` deletes encounters, patients, credit groups and their dependent rows and keeps reference data. It only runs against the local Docker database on port 5433.

## Code layout

| Path | Role |
| --- | --- |
| `Program.cs`, `Cli/CliParser.cs` | Commands and arguments. |
| `DatabaseGuard.cs` | Target checks: local host, scratch name, marker, confirmations. |
| `Model/ModelGraphEngine.cs` | Inserts any EF entity, filling required columns and parents from the model. |
| `Model/ModelAwareCleanup.cs` | Deletes encounters and patients with their dependents in FK order. |
| `Specs/SpecValidator.cs`, `Specs/SeedSpec.cs` | Spec shape, validation and `schema` output. |
| `Specs/BaselineLookups.cs` | The lookups every run ensures. |
| `Specs/SpecRunner.cs` | The transaction, lock, modes and encounter graph. |
| `Specs/BuiltInScenarios.cs` | Finds `scenarios/*.json`. |

## Tests

```sh
dotnet test tests/Seeder.IntegrationTests/Seeder.IntegrationTests.csproj -p:EmsmartBackendRoot=<absolute-backend-path> -p:SkipMigrations=true
```

The database tests start Postgres with Testcontainers, so Docker must be running.
