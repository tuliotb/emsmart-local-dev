# Run the local stack

AppHost launches E2 from the selected backend checkout. Follow the [tooling quickstart](../../../README.md) to install the SDKs, configure the checkouts, and initialize a local database.

## Select checkouts

Set `backend` and `frontend` in the tooling root's `dev.local.json`. Relative paths start at the tooling root. Use `--Emsmart:Backend=<path>` and `--Emsmart:Frontend=<path>` to override those settings when running AppHost directly. Set `database` in the same file or pass `--Emsmart:Database=<name>`.

The frontend needs the `local-full-stack` Angular configuration. Its
`projects/emsmart/src/environments/environment.local-full-stack.ts` points to
`http://127.0.0.1:5001/v1`. The frontend connects to a URL, not a backend directory.

## Start and stop

From the tooling repository root:

```sh
fnm exec --using=20.19.0 ./development/aspire-prototype/run
```

If your shell already uses the required Node version, run the script directly.
It restores the EF tool and launches AppHost via .NET 10's `dnx aspire.cli@17.0.1`
(no manual `aspire` CLI installation required), where `global.json` selects the
.NET 10 SDK and the root `aspire.config.json` points to this AppHost. Alternatively,
from the tooling repository root:

```sh
./development/e2 up --db my-fixtures-local
# or directly via dnx:
dnx aspire.cli@17.0.1 --yes -- run
```

Open the dashboard login URL printed in the terminal. The frontend is available
at `http://127.0.0.1:4200` once its build finishes. Stop AppHost with Ctrl+C.
Persistent containers and their data remain.

After changing the frontend path or AppHost configuration, stop and restart AppHost.

Startup does not run migrations, seed scenarios, or provision Floci resources.
Use the dashboard's migration and Seeder actions when needed. See the
[Aspire guide](../README.md) for those actions and WorkerApp queue selection.

## Confirm what is running

In the API's dashboard logs, check:

```text
Now listening on: http://127.0.0.1:5001
Content root path: /.../EMSmart2.0/src/WebApi
```

The content root identifies the backend checkout actually running. Check the
frontend resource's working directory in the dashboard too.

Common startup messages:

- `ReportingDivisionSyncBackgroundService` watches a Redis stream. “No old
  events” means it finished checking pending events and is waiting for new ones.
- `feature_management_disabled` is intentional. Local configuration disables the
  remote AppConfig feature-management integration.
- “Found credentials” alone does not identify the AWS target. By default,
  `appsettings.json` selects the Floci emulator and AppHost supplies dummy
  credentials. Real AWS requires explicit configuration; see the Aspire guide.

## Where settings come from

- `AppHost.cs` defines the resources and starts the selected backend's projects.
- `EmsmartSettings.cs` resolves the frontend path and supplies local settings to the
  API and workers, including loopback endpoints, dummy AWS credentials, and local
  authentication mode.
- `appsettings.json` contains shared defaults.
- The tooling root's `dev.local.json` supplies checkout paths and the database name.

Normal .NET configuration overrides, including command-line arguments and
environment variables, can override the AppHost JSON settings. Database and AWS
targets are separate choices; changing the frontend path does not reset either one's
data.
