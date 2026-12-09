using System.Globalization;

namespace EMSmart.LocalCli;

internal sealed class CliOptions
{
    private static readonly string[] _commonOptions = ["--backend", "--db", "--json"];
    private static readonly string[] _valueOptions =
        ["--backend", "--db", "--spec", "--spec-file", "--scenario", "--mode", "--seed", "--frontend", "--entity",
            "--only", "--worker-queue", "--wait-timeout", "--service", "--since", "--grep", "--exclude", "--level", "--limit",
            "--query", "--file", "--trace-id", "--min-ms", "--id", "--action", "--field", "--search", "--feature", "--env"];
    private static readonly HashSet<string> _multiValueOptions = new(["--feature", "--env"], StringComparer.Ordinal);
    internal static readonly string[] SeedSources = ["--spec", "--spec-file", "--scenario"];
    private static readonly Dictionary<string, string[]> _commandOptions = new(StringComparer.Ordinal)
    {
        ["doctor"] = [],
        ["db-init"] = ["--skip-br", "--force-rebuild", "--adopt"],
        ["db-drop"] = ["--yes"],
        ["prune"] = ["--dry-run"],
        ["migrate"] = ["--skip-br", "--force-rebuild", "--adopt"],
        ["build"] = ["--with-migrations", "--no-restore"],
        ["seed"] = [.. SeedSources, "--mode", "--seed", "--dry-run", "--yes"],
        ["seed-schema"] = ["--entity", "--search"],
        ["seed-list"] = [],
        ["seed-validate"] = SeedSources,
        ["clean"] = ["--yes"],
        ["up"] = ["--frontend", "--full", "--with-billing-rules", "--no-billing-rules", "--no-audit", "--with-migrations", "--no-build", "--only", "--worker-queue", "--no-frontend", "--detach", "--wait-timeout", "--feature", "--env"],
        ["restart"] = ["--feature", "--env", "--clear-overrides", "--build", "--with-migrations", "--worker-queue", "--frontend", "--no-frontend", "--wait-timeout"],
        ["down"] = ["--drop-db"],
        ["status"] = [],
        ["worker"] = ["--list", "--no-build"],
        ["frontend"] = ["--stop", "--wait-timeout"],
        ["logs"] = ["--service", "--since", "--grep", "--exclude", "--level", "--trace-id", "--limit", "--all-sessions", "--raw", "--console", "-i", "--ignore-case"],
        ["sql"] = ["--query", "--file", "--limit"],
        ["traces"] = ["--service", "--since", "--trace-id", "--min-ms", "--limit", "--grep", "--all-sessions", "--all-spans"],
        ["audit"] = ["--entity", "--id", "--action", "--field", "--search", "--limit", "--status"]
    };

    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _multiOptions = new(StringComparer.Ordinal);
    private string? _target;

    public string Command { get; private set; } = "";
    public bool Help { get; private set; }
    public bool HasTarget => !string.IsNullOrWhiteSpace(_target);
    public string Target => _target ?? "all";
    public string? ExplicitDb => Value("--db");
    public string? ConfiguredDb { get; set; }
    public string Database => ExplicitDb ?? ConfiguredDb ?? Postgres.DefaultDatabase;
    public bool Json => Has("--json");
    public int WaitTimeoutSeconds { get; private set; } = 90;

    public bool Has(string option) => _options.ContainsKey(option);
    public string? Value(string option) => _options.GetValueOrDefault(option);
    public IReadOnlyList<string> Values(string option) =>
        _multiOptions.TryGetValue(option, out var values) ? values : [];

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            if (argument is "-h" or "--help")
            {
                options.Help = true;
                return options;
            }

            // Allow the optional separator before seed-validate's input flags.
            if (argument == "--" && options.Command == "seed-validate")
            {
                continue;
            }

            if (!argument.StartsWith('-'))
            {
                if (options.Command.Length == 0 && _commandOptions.ContainsKey(argument))
                {
                    options.Command = argument;
                }
                else if (options.Command == "build" && options._target is null &&
                         (argument == "all" || DotnetProjects.BuildTargets.ContainsKey(argument)))
                {
                    options._target = argument;
                }
                else if (options.Command is "worker" or "frontend" && options._target is null)
                {
                    options._target = argument;
                }
                else
                {
                    throw new CliException($"Unexpected argument '{argument}'. Use --help for usage.");
                }
                continue;
            }

            var parts = argument.Split('=', 2);
            var flag = parts[0];
            if (!_commonOptions.Contains(flag) &&
                (options.Command.Length == 0 || !_commandOptions[options.Command].Contains(flag)))
            {
                throw new CliException($"Unknown option '{flag}'. Use --help for usage.");
            }

            if (_valueOptions.Contains(flag))
            {
                string? value;
                if (parts.Length == 2)
                {
                    value = parts[1];
                }
                else if (flag == "--grep" && options.Command == "logs" && i + 2 < args.Length && args[i + 1] == "-i")
                {
                    // Accept unix-style `e2 logs --grep -i <pattern>` alongside `e2 logs -i --grep <pattern>`.
                    options._options["--ignore-case"] = "";
                    i += 2;
                    value = args[i];
                }
                else
                {
                    value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
                }
                if (value is null)
                {
                    throw new CliException($"{flag} requires a value.");
                }
                options._options[flag] = value;
                if (_multiValueOptions.Contains(flag))
                {
                    if (!options._multiOptions.TryGetValue(flag, out var list))
                    {
                        list = [];
                        options._multiOptions[flag] = list;
                    }
                    list.Add(value);
                }
            }
            else if (parts.Length == 1)
            {
                options._options[flag == "-i" ? "--ignore-case" : flag] = "";
            }
            else
            {
                throw new CliException($"{flag} does not take a value.");
            }
        }

        if (options.Command.Length == 0)
        {
            throw new CliException("Choose a command. Use --help for usage.");
        }
        if (options.Value("--mode") is { } mode && mode is not ("upsert" or "append" or "reset-scenario"))
        {
            throw new CliException("--mode must be upsert, append, or reset-scenario.");
        }
        if (options.Value("--seed") is { } seed)
        {
            if (!int.TryParse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                throw new CliException("--seed must be an integer.");
            }
            options._options["--seed"] = number.ToString(CultureInfo.InvariantCulture);
        }
        if (options.Value("--only") is { } profile && !profile.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException("--only accepts the 'api' profile.");
        }
        if (options.Has("--worker-queue") && string.IsNullOrWhiteSpace(options.Value("--worker-queue")))
        {
            throw new CliException("--worker-queue requires a non-empty queue ID.");
        }
        if (options.Value("--wait-timeout") is { } timeout)
        {
            if (!int.TryParse(timeout, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            {
                throw new CliException("--wait-timeout must be a positive number of seconds.");
            }
            options.WaitTimeoutSeconds = seconds;
        }
        if (options.Command == "worker" && !options.Has("--list") && string.IsNullOrWhiteSpace(options._target))
        {
            throw new CliException("worker requires a queue ID (for example: e2 worker encounter-import-queue) or --list.");
        }
        if (options.Command == "frontend" && options.Has("--stop") && !string.IsNullOrWhiteSpace(options._target))
        {
            throw new CliException("frontend --stop does not accept a checkout path.");
        }
        if (options.Command == "seed-schema" && options.Has("--entity") && options.Has("--search"))
        {
            throw new CliException("Pass either --entity or --search to seed-schema, not both.");
        }
        if (options.Command == "restart" && options.Has("--frontend") && options.Has("--no-frontend"))
        {
            throw new CliException("Pass either --frontend or --no-frontend to restart, not both.");
        }
        _ = ParseEnvironmentOverrides(options);
        return options;
    }

    internal static Dictionary<string, string> ParseEnvironmentOverrides(CliOptions options)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in options.Values("--feature"))
        {
            var parts = entry.Split('=', 2);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]))
            {
                throw new CliException($"--feature expects '<name>=<true|false>' (got '{entry}').");
            }
            var normalized = parts[1].Trim().ToLowerInvariant();
            if (normalized is not ("true" or "false"))
            {
                throw new CliException($"--feature value for '{parts[0]}' must be 'true' or 'false' (got '{parts[1]}').");
            }
            result[$"FeatureFlags__{parts[0].Trim()}"] = normalized;
        }
        foreach (var entry in options.Values("--env"))
        {
            var parts = entry.Split('=', 2);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]))
            {
                throw new CliException($"--env expects '<KEY>=<VALUE>' (got '{entry}').");
            }
            result[parts[0].Trim()] = parts[1];
        }
        return result;
    }

    public int IntegerOption(string flag, int fallback, int minimum = 1)
    {
        if (Value(flag) is not { } value)
        {
            return fallback;
        }
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < minimum)
        {
            throw new CliException($"{flag} must be {(minimum == 0 ? "a nonnegative" : "a positive")} integer.");
        }
        return number;
    }

    public static string Usage(string command)
    {
        const string json = " [--json]";
        const string common = " [--backend <path>] [--db <name>]" + json;
        string[] usages =
        [
            "doctor" + common,
            "db-init [--skip-br] [--force-rebuild] [--adopt]" + common,
            "db-drop --db <name> --yes" + json,
            "prune [--dry-run]" + common,
            "migrate [--skip-br] [--force-rebuild] [--adopt]" + common,
            "build [api|worker|br|audit|seeder|all] [--with-migrations] [--no-restore]" + common,
            "seed (--spec <json> | --spec-file <path> | --scenario <name>) [--mode upsert|append|reset-scenario] [--seed N] [--dry-run] [--yes]" + common,
            "seed-schema [--entity <Name> | --search <text>]" + common,
            "seed-list" + common,
            "seed-validate (--spec <json> | --spec-file <path> | --scenario <name>)" + common,
            "clean --yes" + common,
            "up [--worker-queue <queue-id>] [--with-billing-rules] [--frontend <path>] [--full] [--no-audit] [--feature <name>=<true|false>] [--env <KEY>=<VALUE>] [--with-migrations] [--no-build] [--detach] [--wait-timeout <seconds>]" + common,
            "restart [--feature <name>=<true|false>] [--env <KEY>=<VALUE>] [--clear-overrides] [--build] [--with-migrations] [--worker-queue <queue-id>] [--frontend <path> | --no-frontend] [--wait-timeout <seconds>]" + json,
            "down [--drop-db]" + common,
            "status" + json,
            "worker (<queue-id> [--no-build] | --list)" + json,
            "frontend (<path> [--wait-timeout <seconds>] | --stop)" + json,
            "logs [--service <name|all>] [--since <duration>] [--grep <text>] [-i|--ignore-case] [--exclude <text>] [--level <level>] [--trace-id <id>] [--db <name>] [--all-sessions] [--console] [--raw] [--limit <n>]" + json,
            "sql --db <db> (--query <sql> | --file <path>) [--limit <n>]" + json,
            "traces [--service <name>] [--since <duration>] [--grep <text>] [--trace-id <id>] [--min-ms <n>] [--all-sessions] [--all-spans] [--limit <n>]" + json,
            "audit [--entity <name>] [--id <entityId>] [--action <action>] [--field <field>] [--search <text>] [--limit <n>] [--status]" + json
        ];
        return "EMSmart local development commands" + Environment.NewLine +
            string.Join(Environment.NewLine, usages.Where(usage => command.Length == 0 || usage.Split(' ')[0] == command)
                .Select(usage => $"  e2 {usage}"));
    }
}
