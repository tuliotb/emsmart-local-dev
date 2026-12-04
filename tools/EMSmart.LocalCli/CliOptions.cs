using System.Globalization;

namespace EMSmart.LocalCli;

internal sealed class CliOptions
{
    private static readonly string[] _commonOptions = ["--backend", "--db", "--json"];
    private static readonly string[] _valueOptions =
        ["--backend", "--db", "--spec", "--spec-file", "--recipe", "--scenario", "--mode", "--seed", "--frontend", "--entity",
            "--only", "--worker-queue", "--wait-timeout", "--otel", "--service", "--since", "--grep", "--exclude", "--level", "--limit",
            "--query", "--file", "--trace-id", "--min-ms", "--id", "--action", "--field", "--search"];
    internal static readonly string[] SeedSources = ["--spec", "--spec-file", "--recipe", "--scenario"];
    private static readonly Dictionary<string, string[]> _commandOptions = new(StringComparer.Ordinal)
    {
        ["doctor"] = [],
        ["db-init"] = ["--skip-br", "--force-rebuild", "--adopt"],
        ["db-drop"] = ["--yes"],
        ["migrate"] = ["--skip-br", "--force-rebuild", "--adopt"],
        ["build"] = ["--with-migrations", "--no-restore"],
        ["seed"] = [.. SeedSources, "--mode", "--seed", "--dry-run", "--yes"],
        ["seed-schema"] = ["--entity"],
        ["seed-list"] = [],
        ["seed-validate"] = ["--spec", "--spec-file", "--recipe"],
        ["clean"] = ["--yes"],
        ["up"] = ["--frontend", "--no-billing-rules", "--with-migrations", "--no-build", "--only", "--worker-queue", "--no-frontend", "--detach", "--wait-timeout", "--otel"],
        ["down"] = [],
        ["status"] = [],
        ["worker"] = [],
        ["logs"] = ["--service", "--since", "--grep", "--exclude", "--level", "--trace-id", "--limit", "--all-sessions", "--raw", "--console"],
        ["sql"] = ["--query", "--file", "--limit"],
        ["traces"] = ["--service", "--since", "--trace-id", "--min-ms", "--limit"],
        ["audit"] = ["--entity", "--id", "--action", "--field", "--search", "--limit", "--status"]
    };

    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private string? _target;

    public string Command { get; private set; } = "";
    public bool Help { get; private set; }
    public string Target => _target ?? "all";
    public string? ExplicitDb => Value("--db");
    public string? ConfiguredDb { get; set; }
    public string Database => ExplicitDb ?? ConfiguredDb ?? Postgres.DefaultDatabase;
    public bool Json => Has("--json");
    public int WaitTimeoutSeconds { get; private set; } = 90;

    public bool Has(string option) => _options.ContainsKey(option);
    public string? Value(string option) => _options.GetValueOrDefault(option);

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            if (argument is "-h" or "--help")
            {
                options.Help = true;
                if (options.Command == "worker" && string.IsNullOrWhiteSpace(options._target))
        {
            throw new CliException("worker requires a queue ID (for example: e2 worker encounter-import-queue).");
        }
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
                else if (options.Command == "worker" && options._target is null)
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
                var value = parts.Length == 2 ? parts[1] :
                    i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
                options._options[flag] = value ?? throw new CliException($"{flag} requires a value.");
            }
            else if (parts.Length == 1)
            {
                options._options[flag] = "";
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
        if (options.Value("--otel") is { } otel && otel is not ("aspire" or "lgtm"))
        {
            throw new CliException("--otel must be aspire or lgtm.");
        }
        if (options.Command == "worker" && string.IsNullOrWhiteSpace(options._target))
        {
            throw new CliException("worker requires a queue ID (for example: e2 worker encounter-import-queue).");
        }
        return options;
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
            "migrate [--skip-br] [--force-rebuild] [--adopt]" + common,
            "build [api|worker|br|seeder|all] [--with-migrations] [--no-restore]" + common,
            "seed (--spec <json> | --spec-file <path> | --recipe <name-or-path> | --scenario <name>) [--mode upsert|append|reset-scenario] [--seed N] [--dry-run] [--yes]" + common,
            "seed-schema [--entity <Name>]" + common,
            "seed-list" + common,
            "seed-validate (--spec <json> | --spec-file <path> | --recipe <name-or-path>)" + common,
            "clean --yes" + common,
            "up [--only api] [--worker-queue <queue-id>] [--frontend <path>] [--no-frontend] [--no-billing-rules] [--with-migrations] [--no-build] [--detach] [--wait-timeout <seconds>] [--otel aspire|lgtm]" + common,
            "down" + common,
            "status" + json,
            "worker <queue-id>" + json,
            "logs [--service <name|all>] [--since <duration>] [--grep <text>] [--exclude <text>] [--level <level>] [--trace-id <id>] [--db <name>] [--all-sessions] [--console] [--raw] [--limit <n>]" + json,
            "sql --db <db> (--query <sql> | --file <path>) [--limit <n>]" + json,
            "traces [--service <name>] [--since <duration>] [--trace-id <id>] [--min-ms <n>] [--limit <n>]" + json,
            "audit [--entity <name>] [--id <entityId>] [--action <action>] [--field <field>] [--search <text>] [--limit <n>] [--status]" + json
        ];
        return "EMSmart local development commands" + Environment.NewLine +
            string.Join(Environment.NewLine, usages.Where(usage => command.Length == 0 || usage.Split(' ')[0] == command)
                .Select(usage => $"  e2 {usage}"));
    }
}
