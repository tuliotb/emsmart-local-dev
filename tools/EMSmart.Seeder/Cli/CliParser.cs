using EMSmart.Seeder.Models;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.Cli;

/// <summary>
/// Side-effect-free parser for the supported commands: list, describe, run, and ui.
/// </summary>
internal static class CliParser
{
    public static CliParseResult Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return CliParseResult.Failed("A command is required.");
        }

        var verb = args[0].ToLowerInvariant();
        return verb switch
        {
            "--help" or "-h" or "help" => args.Length == 1
                ? CliParseResult.HelpRequested()
                : CliParseResult.Failed("The help command does not accept additional arguments."),
            "list" => ParseCatalogCommand(args, verb),
            "schema" => ParseSchema(args),
            "schema-index" => ParseCatalogCommand(args, verb),
            "validate" => ParseValidate(args),
            "describe" => ParseDescribe(args),
            "run" => ParseRun(args),
            "clean" => ParseDatabaseOperation(args, "clean"),
            "rebuild" => ParseDatabaseOperation(args, "rebuild"),
            "ui" => ParseUi(args),
            _ => CliParseResult.Failed($"Unknown command '{args[0]}'.")
        };
    }

    private static CliParseResult ParseDatabaseOperation(string[] args, string verb)
    {
        string? connectionString = null;
        var yesFlag = false;

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--yes")
            {
                if (yesFlag)
                {
                    return CliParseResult.Failed("The --yes option may only be supplied once.");
                }
                yesFlag = true;
            }
            else if (arg == "--connection-string")
            {
                if (!TryReadValue(args, ref i, arg, out var value, out var error))
                {
                    return CliParseResult.Failed(error!);
                }
                if (connectionString is not null)
                {
                    return CliParseResult.Failed("The connection string may only be supplied once.");
                }
                connectionString = value;
            }
            else if (arg.StartsWith("--connection-string=", StringComparison.OrdinalIgnoreCase))
            {
                if (connectionString is not null)
                {
                    return CliParseResult.Failed("The connection string may only be supplied once.");
                }
                connectionString = arg["--connection-string=".Length..];
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    return CliParseResult.Failed("The --connection-string option requires a value.");
                }
            }
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (connectionString is not null)
                {
                    return CliParseResult.Failed("The connection string may only be supplied once.");
                }
                connectionString = arg;
            }
            else
            {
                return CliParseResult.Failed($"Unknown argument '{arg}'.");
            }
        }

        return CliParseResult.Succeeded(new CliCommand(verb, null, null, null, yesFlag, ConnectionString: connectionString));
    }

    private static CliParseResult ParseCatalogCommand(string[] args, string verb)
    {
        if (args.Length == 1 || (args.Length == 2 && args[1] == "--json"))
        {
            return CliParseResult.Succeeded(new CliCommand(verb, null, null, null, false, Json: args.Length == 2));
        }

        return CliParseResult.Failed($"The '{verb}' command does not accept additional arguments other than --json.");
    }

    private static CliParseResult ParseSchema(string[] args)
    {
        var json = args.Skip(1).Count(arg => arg == "--json");
        var options = args.Skip(1).Where(arg => arg != "--json").ToArray();
        if (json > 1 || options is not ([] or ["--entity", _]) ||
            (options.Length == 2 && (string.IsNullOrWhiteSpace(options[1]) || options[1].StartsWith("--", StringComparison.Ordinal))))
        {
            return CliParseResult.Failed("Usage: schema [--entity <Name>] [--json].");
        }

        return CliParseResult.Succeeded(new CliCommand("schema", null, null, null, false,
            Json: json == 1, Entity: options.Length == 2 ? options[1] : null));
    }

    private static CliParseResult ParseValidate(string[] args)
    {
        var json = args.Skip(1).Count(arg => arg == "--json");
        var options = args.Skip(1).Where(arg => arg != "--json").ToArray();
        if (json > 1 || options.Length != 2 || string.IsNullOrWhiteSpace(options[1]) || options[1].StartsWith("--"))
        {
            return CliParseResult.Failed("Usage: validate (--spec <json> | --spec-file <path> | --recipe <path>) [--json].");
        }

        var command = new CliCommand("validate", null, null, null, false, Json: json == 1);
        return options[0] switch
        {
            "--spec" => CliParseResult.Succeeded(command with { SpecJson = options[1] }),
            "--spec-file" => CliParseResult.Succeeded(command with { SpecPath = options[1] }),
            "--recipe" => CliParseResult.Succeeded(command with { RecipePath = options[1] }),
            _ => CliParseResult.Failed($"Unknown argument '{options[0]}'.")
        };
    }

    private static CliParseResult ParseDescribe(string[] args)
    {
        if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            return CliParseResult.Failed("'describe' requires exactly one scenario name.");
        }

        return CliParseResult.Succeeded(new CliCommand("describe", args[1], null, null, false));
    }

    private static CliParseResult ParseUi(string[] args)
    {
        if (args.Length == 1)
        {
            return CliParseResult.Succeeded(new CliCommand("ui", null, null, null, false, 5111));
        }

        if (args.Length != 3 || !args[1].Equals("--port", StringComparison.OrdinalIgnoreCase))
        {
            return CliParseResult.Failed("Usage: ui [--port <number>].");
        }

        if (!int.TryParse(args[2], out var port) || port is < 1024 or > 65535)
        {
            return CliParseResult.Failed("The UI port must be between 1024 and 65535.");
        }

        return CliParseResult.Succeeded(new CliCommand("ui", null, null, null, false, port));
    }

    private static CliParseResult ParseRun(string[] args)
    {
        string? scenarioName = null;
        string? recipePath = null;
        int? fakerSeed = null;
        string? tenant = null;
        string? mode = null;
        string? connectionString = null;
        var yesFlag = false;
        string? specJson = null;
        string? specPath = null;
        var dryRun = false;
        var json = false;
        var parameters = new Dictionary<string, object?>();

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--scenario":
                    if (!TryReadValue(args, ref i, arg, out var scenario, out var scenarioError))
                    {
                        return CliParseResult.Failed(scenarioError!);
                    }

                    if (scenarioName is not null)
                    {
                        return CliParseResult.Failed("The --scenario option may only be supplied once.");
                    }

                    scenarioName = scenario;
                    break;

                case "--recipe":
                    if (!TryReadValue(args, ref i, arg, out var recipe, out var recipeError))
                    {
                        return CliParseResult.Failed(recipeError!);
                    }

                    if (recipePath is not null)
                    {
                        return CliParseResult.Failed("The --recipe option may only be supplied once.");
                    }

                    recipePath = recipe;
                    break;

                case "--spec":
                case "--spec-file":
                    if (specJson is not null || specPath is not null)
                    {
                        return CliParseResult.Failed("Supply only one of --spec and --spec-file.");
                    }

                    if (!TryReadValue(args, ref i, arg, out var specValue, out var specError))
                    {
                        return CliParseResult.Failed(specError!);
                    }

                    if (arg == "--spec")
                    {
                        specJson = specValue;
                    }
                    else
                    {
                        specPath = specValue;
                    }
                    break;

                case "--dry-run":
                    if (dryRun)
                    {
                        return CliParseResult.Failed("The --dry-run option may only be supplied once.");
                    }
                    dryRun = true;
                    break;

                case "--json":
                    if (json)
                    {
                        return CliParseResult.Failed("The --json option may only be supplied once.");
                    }
                    json = true;
                    break;

                case "--seed":
                    if (!TryReadValue(args, ref i, arg, out var seedText, out var seedError))
                    {
                        return CliParseResult.Failed(seedError!);
                    }

                    if (fakerSeed.HasValue)
                    {
                        return CliParseResult.Failed("The --seed option may only be supplied once.");
                    }

                    if (!int.TryParse(seedText, out var seed))
                    {
                        return CliParseResult.Failed($"Invalid seed value '{seedText}'.");
                    }

                    fakerSeed = seed;
                    break;

                case "--tenant":
                    if (!TryReadValue(args, ref i, arg, out var tenantValue, out var tenantError))
                    {
                        return CliParseResult.Failed(tenantError!);
                    }

                    if (tenant is not null)
                    {
                        return CliParseResult.Failed("The --tenant option may only be supplied once.");
                    }

                    tenant = tenantValue;
                    break;

                case "--mode":
                    if (!TryReadValue(args, ref i, arg, out var modeValue, out var modeError))
                    {
                        return CliParseResult.Failed(modeError!);
                    }

                    if (mode is not null)
                    {
                        return CliParseResult.Failed("The --mode option may only be supplied once.");
                    }

                    mode = modeValue;
                    break;

                case "--yes":
                    if (yesFlag)
                    {
                        return CliParseResult.Failed("The --yes option may only be supplied once.");
                    }

                    yesFlag = true;
                    break;

                case "--connection-string":
                    if (!TryReadValue(args, ref i, arg, out var explicitConnection, out var connectionError))
                    {
                        return CliParseResult.Failed(connectionError!);
                    }

                    if (connectionString is not null)
                    {
                        return CliParseResult.Failed("The connection string may only be supplied once.");
                    }

                    connectionString = explicitConnection;
                    break;

                default:
                    if (arg.StartsWith("--connection-string=", StringComparison.OrdinalIgnoreCase))
                    {
                        if (connectionString is not null)
                        {
                            return CliParseResult.Failed("The connection string may only be supplied once.");
                        }

                        connectionString = arg["--connection-string=".Length..];
                        if (string.IsNullOrWhiteSpace(connectionString))
                        {
                            return CliParseResult.Failed("The --connection-string option requires a value.");
                        }
                    }
                    else if (arg.StartsWith("--param:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parameterResult = ParseParameter(args, ref i, arg, parameters);
                        if (parameterResult is not null)
                        {
                            return CliParseResult.Failed(parameterResult);
                        }
                    }
                    else if (!arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        if (connectionString is not null)
                        {
                            return CliParseResult.Failed("The connection string may only be supplied once.");
                        }

                        connectionString = arg;
                    }
                    else
                    {
                        return CliParseResult.Failed($"Unknown argument '{arg}'.");
                    }
                    break;
            }
        }

        if (new[] { scenarioName, recipePath, specJson, specPath }.Count(value => !string.IsNullOrWhiteSpace(value)) != 1)
        {
            return CliParseResult.Failed("'run' requires exactly one of --scenario <name>, --recipe <path>, --spec <json>, or --spec-file <path>.");
        }

        var modeValueToParse = mode ?? "upsert";
        var normalizedMode = NormalizeMode(modeValueToParse);
        if (!Enum.TryParse<SeedRunMode>(normalizedMode, ignoreCase: true, out var parsedMode) || !Enum.IsDefined(parsedMode))
        {
            return CliParseResult.Failed($"Invalid mode '{modeValueToParse}'. Valid values: upsert, append, reset-scenario.");
        }

        var runRequest = new SeedRunRequest(
            scenarioName ?? string.Empty,
            recipePath,
            tenant ?? "EMS|MC",
            fakerSeed ?? 12345,
            parsedMode,
            parameters,
            connectionString ?? string.Empty,
            TenantProvided: tenant is not null,
            FakerSeedProvided: fakerSeed.HasValue,
            ModeProvided: mode is not null);

        return CliParseResult.Succeeded(new CliCommand("run", scenarioName, recipePath, runRequest, yesFlag, SpecJson: specJson, SpecPath: specPath, DryRun: dryRun, Json: json));
    }

    private static string? ParseParameter(string[] args, ref int index, string arg, IDictionary<string, object?> parameters)
    {
        var parameterText = arg["--param:".Length..];
        string key;
        string value;
        var equalsIndex = parameterText.IndexOf('=');
        if (equalsIndex >= 0)
        {
            key = parameterText[..equalsIndex];
            value = parameterText[(equalsIndex + 1)..];
        }
        else
        {
            key = parameterText;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return $"Parameter override '{arg}' must be --param:Key=Value or --param:Key Value.";
            }

            value = args[++index];
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return "Parameter override names cannot be empty.";
        }

        if (!ParameterOverrideTracker.TryAdd(parameters, key, value))
        {
            return $"Duplicate parameter override '{key}'.";
        }

        return null;
    }

    private static bool TryReadValue(string[] args, ref int index, string option, out string? value, out string? error)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = null;
            error = $"The {option} option requires a value.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static string NormalizeMode(string mode) =>
        mode.Equals("reset-scenario", StringComparison.OrdinalIgnoreCase)
            ? nameof(SeedRunMode.ResetScenario)
            : mode;

    public static void PrintUsage()
    {
        Console.WriteLine("EMSmart Local Seeder");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet run -- list [--json]");
        Console.WriteLine("  dotnet run -- schema [--entity <Name>] [--json]");
        Console.WriteLine("  dotnet run -- validate (--spec <json> | --spec-file <path> | --recipe <path>) [--json]");
        Console.WriteLine("  dotnet run -- describe <scenario>");
        Console.WriteLine("  dotnet run -- run --scenario <name> [options]");
        Console.WriteLine("  dotnet run -- run --recipe <path> [options]");
        Console.WriteLine("  dotnet run -- run (--spec <json> | --spec-file <path>) [options]");
        Console.WriteLine("  dotnet run -- clean [--yes]");
        Console.WriteLine("  dotnet run -- rebuild [--yes]");
        Console.WriteLine("  dotnet run -- ui [--port 5111]");
        Console.WriteLine();
        Console.WriteLine("Run options:");
        Console.WriteLine("  --scenario <name>        Scenario to run");
        Console.WriteLine("  --recipe <path>          Recipe JSON file path");
        Console.WriteLine("  --spec <json>            Inline declarative seed spec");
        Console.WriteLine("  --spec-file <path>       Declarative seed spec file");
        Console.WriteLine("  --dry-run                Run against the existing schema and roll back");
        Console.WriteLine("  --json                   Print one JSON result to stdout");
        Console.WriteLine("  --mode <mode>            Run mode: upsert, append, reset-scenario (default: upsert)");
        Console.WriteLine("  --seed <number>          Faker seed for deterministic data (default: 12345)");
        Console.WriteLine("  --tenant <name>          Tenant identifier (default: EMS|MC)");
        Console.WriteLine("  --param:Key=Value        Override a specific parameter");
        Console.WriteLine("  --yes                    Skip confirmation for destructive modes");
        Console.WriteLine("  EMSEEDER_CONNECTION       Recommended PostgreSQL connection string source");
        Console.WriteLine("  --connection-string <value> or [connection-string]  Supported but discouraged; prefer EMSEEDER_CONNECTION");
        Console.WriteLine();
        Console.WriteLine("Database operations (local Docker database only):");
        Console.WriteLine("  clean                   Delete all encounter, patient, and dependent business data; keep reference data");
        Console.WriteLine("  rebuild                 Recreate the database, migrate both schemas, and seed the default baseline");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  dotnet run -- list [--json]");
        Console.WriteLine("  dotnet run -- schema [--entity <Name>] [--json]");
        Console.WriteLine("  dotnet run -- validate (--spec <json> | --spec-file <path> | --recipe <path>) [--json]");
        Console.WriteLine("  dotnet run -- describe post-track-change-rule");
        Console.WriteLine("  dotnet run -- run --scenario post-track-change-rule --seed 12345");
        Console.WriteLine("  dotnet run -- run --recipe recipes/my-recipe.json --param:encounterCount=5");
    }
}

internal static class ParameterOverrideTracker
{
    internal static bool TryAdd(IDictionary<string, object?> parameters, string key, object? value)
    {
        if (parameters.Keys.Any(existing => existing.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        parameters.Add(key, value);
        return true;
    }
}
