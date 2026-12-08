using EMSmart.Seeder.Reporting;

namespace EMSmart.Seeder.Cli;

/// <summary>A parsed command. Exactly one of SpecJson, SpecPath or Scenario is set for run and validate.</summary>
internal sealed record CliCommand(string Verb)
{
    public bool Json { get; init; }
    public bool Yes { get; init; }
    public bool DryRun { get; init; }
    public string? ConnectionString { get; init; }
    public string? SpecJson { get; init; }
    public string? SpecPath { get; init; }
    public string? Scenario { get; init; }
    public string? Entity { get; init; }
    public string? Search { get; init; }
    public SeedRunMode Mode { get; init; } = SeedRunMode.Upsert;
    public int Seed { get; init; } = 12345;
}

internal enum CliParseOutcome
{
    Success,
    Help,
    Error
}

/// <summary>Parse result that keeps process exit and console output at the application boundary.</summary>
internal sealed record CliParseResult(CliParseOutcome Outcome, CliCommand? Command = null, string? ErrorMessage = null)
{
    public static CliParseResult Succeeded(CliCommand command) => new(CliParseOutcome.Success, command);
    public static CliParseResult HelpRequested() => new(CliParseOutcome.Help);
    public static CliParseResult Failed(string message) => new(CliParseOutcome.Error, ErrorMessage: message);
}

/// <summary>Side-effect-free parser for list, schema, schema-index, validate, run and clean.</summary>
internal static class CliParser
{
    private const string Connection = "--connection-string";
    private static readonly string[] _sources = ["--spec", "--spec-file", "--scenario"];
    private static readonly HashSet<string> _flags = ["--json", "--yes", "--dry-run"];
    private static readonly Dictionary<string, string[]> _options = new()
    {
        ["list"] = ["--json"],
        ["schema-index"] = ["--json"],
        ["schema"] = ["--entity", "--search", "--json"],
        ["validate"] = [.. _sources, "--json"],
        ["run"] = [.. _sources, "--mode", "--seed", "--dry-run", "--json", "--yes", Connection],
        ["clean"] = ["--yes", Connection]
    };

    public static CliParseResult Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return CliParseResult.Failed("A command is required.");
        }

        var verb = args[0].ToLowerInvariant();
        if (verb is "--help" or "-h" or "help")
        {
            return args.Length == 1 ? CliParseResult.HelpRequested() : CliParseResult.Failed("The help command does not accept additional arguments.");
        }
        if (!_options.TryGetValue(verb, out var allowed))
        {
            return CliParseResult.Failed($"Unknown command '{args[0]}'.");
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            var (option, value) = arg.StartsWith(Connection + "=", StringComparison.OrdinalIgnoreCase) ? (Connection, arg[(Connection.Length + 1)..])
                : arg.StartsWith("--", StringComparison.Ordinal) ? (arg, null)
                : (Connection, arg);
            if (!allowed.Contains(option))
            {
                return CliParseResult.Failed($"Unknown argument '{arg}'.");
            }
            if (values.ContainsKey(option))
            {
                return CliParseResult.Failed(option == Connection
                    ? "The connection string may only be supplied once." : $"The {option} option may only be supplied once.");
            }
            if (!_flags.Contains(option) && value is null)
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return CliParseResult.Failed($"The {option} option requires a value.");
                }
                value = args[++i];
            }
            if (!_flags.Contains(option) && string.IsNullOrWhiteSpace(value))
            {
                return CliParseResult.Failed($"The {option} option requires a value.");
            }
            values[option] = value;
        }

        if (verb is "run" or "validate" && _sources.Count(values.ContainsKey) != 1)
        {
            return CliParseResult.Failed($"'{verb}' requires exactly one of --scenario <name>, --spec <json>, or --spec-file <path>.");
        }
        if (verb == "schema" && values.ContainsKey("--entity") && values.ContainsKey("--search"))
        {
            return CliParseResult.Failed("Pass either --entity or --search to schema, not both.");
        }

        var mode = values.GetValueOrDefault("--mode") ?? "upsert";
        if (!Enum.TryParse<SeedRunMode>(mode.Replace("-", ""), ignoreCase: true, out var parsedMode) || !Enum.IsDefined(parsedMode))
        {
            return CliParseResult.Failed($"Invalid mode '{mode}'. Valid values: upsert, append, reset-scenario.");
        }
        var seed = 12345;
        if (values.GetValueOrDefault("--seed") is { } seedText && !int.TryParse(seedText, out seed))
        {
            return CliParseResult.Failed($"Invalid seed value '{seedText}'.");
        }

        return CliParseResult.Succeeded(new CliCommand(verb)
        {
            Json = values.ContainsKey("--json"),
            Yes = values.ContainsKey("--yes"),
            DryRun = values.ContainsKey("--dry-run"),
            ConnectionString = values.GetValueOrDefault(Connection),
            SpecJson = values.GetValueOrDefault("--spec"),
            SpecPath = values.GetValueOrDefault("--spec-file"),
            Scenario = values.GetValueOrDefault("--scenario"),
            Entity = values.GetValueOrDefault("--entity"),
            Search = values.GetValueOrDefault("--search"),
            Mode = parsedMode,
            Seed = seed
        });
    }

    public static void PrintUsage()
    {
        Console.WriteLine("""
            EMSmart Local Seeder

            Usage:
              list [--json]                                   Built-in scenarios (scenarios/*.json)
              schema [--entity <Name> | --search <text>] [--json]  Spec fields, entity search, or one EF entity's columns and keys
              schema-index --json                             Every EF entity's schema, for e2 seed-schema
              validate (--scenario <name> | --spec <json> | --spec-file <path>) [--json]
              run (--scenario <name> | --spec <json> | --spec-file <path>) [options] [connection-string]
              clean [--yes] [connection-string]               Delete encounters, patients and their data; keep reference data

            Run options:
              --mode <mode>       upsert (default), append, or reset-scenario
              --seed <number>     Fixes the clock and generated values (default: 12345)
              --dry-run           Seed inside a transaction, report, then roll back
              --json              Print one JSON result to stdout
              --yes               Skip confirmation for reset-scenario and clean

            Connection: set EMSEEDER_CONNECTION (preferred) or pass --connection-string <value>.
            Only local scratch databases (-local, -dev, -test, -tests) with the local-v1 marker are accepted.

            Examples:
              run --scenario dev-default
              run --spec-file my-fixture.json --mode reset-scenario --yes --json
            """);
    }
}
