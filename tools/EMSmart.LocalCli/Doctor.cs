using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal sealed record LocalProcess(string Name, int Pid);

internal static class Doctor
{
    internal const string StartContainersCommand = "docker compose -f development/local-development/docker-compose.yml up -d";

    internal static readonly string[] RequiredContainers = [Postgres.Container, "local-development-cache-1",
        "local-development-aws-1", "local-development-otel-1"];

    private static readonly (string Name, Regex Command)[] _processPatterns =
    [
        ("api", new(@"EMSmartApi\.WebApi\.dll|WebApi\.(?:dll|exe)|src[/\\]WebApi", RegexOptions.IgnoreCase)),
        ("audit-inbox", new(@"[/\\]AuditInbox(?:\.dll|\.exe)?(?:[""\s]|$)", RegexOptions.IgnoreCase)),
        ("billing-rules", new(@"BillingRules\.WorkerApp\.(?:dll|exe)|BillingRules\.WorkerApp", RegexOptions.IgnoreCase)),
        ("worker", new(@"WorkerApp\.(?:dll|exe)|src[/\\]WorkerApp", RegexOptions.IgnoreCase)),
        ("frontend", new(@"@angular[/\\]cli[/\\]bin[/\\]ng\.js|\bng serve", RegexOptions.IgnoreCase))
    ];

    internal static LocalProcess[] ParseProcesses(string output, int excludePid = 0)
    {
        var processes = new List<LocalProcess>();
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            var space = trimmed.IndexOfAny([' ', '\t']);
            if (space < 0 || !int.TryParse(trimmed.AsSpan(0, space), out var pid) || pid <= 0 || pid == excludePid)
            {
                continue;
            }
            var command = trimmed[(space + 1)..];
            if (command.Contains("e2 doctor") || command.Contains("ps -axo") ||
                command.Contains("Get-CimInstance Win32_Process") || command.Contains("grep"))
            {
                continue;
            }
            foreach (var pattern in _processPatterns)
            {
                if (pattern.Command.IsMatch(command))
                {
                    processes.Add(new LocalProcess(pattern.Name, pid));
                    break;
                }
            }
        }
        return [.. processes];
    }

    private static async Task<LocalProcess[]> ReadProcessesAsync(ProcessRunner runner)
    {
        string[] command = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-Command", """Get-CimInstance Win32_Process | ForEach-Object { "$($_.ProcessId) $($_.CommandLine)" }"""]
            : ["ps", "-axo", "pid=,command="];
        try
        {
            var result = await runner.RunAsync(command, timeoutSeconds: 10);
            return result.Ok ? ParseProcesses(result.Stdout, Environment.ProcessId) : [];
        }
        catch (CliException)
        {
            return [];
        }
    }

    internal static string NextStep(string db, IEnumerable<bool> containers) =>
        containers.All(up => up) ? $"{Program.Launcher} db-init --db {db} --json" : StartContainersCommand;

    public static async Task<int> RunAsync(string db, string toolingRoot, string backend, ProcessRunner runner, Postgres postgres,
        MigrationCache cache, ConsoleOutput output)
    {
        var running = await postgres.RunningContainersAsync();
        var containers = RequiredContainers.ToDictionary(name => name, running.Contains);
        var hashes = MigrationCache.Hashes(backend);
        var template = MigrationCache.TemplateName(hashes, skipBr: false);
        var cacheReport = new Dictionary<string, object>
        {
            ["e2Bundle"] = cache.Ready("e2", hashes["e2"]),
            ["brBundle"] = cache.Ready("br", hashes["br"]),
            ["template"] = template
        };
        var database = new Dictionary<string, object?>();
        bool ready = false;
        if (running.Contains(Postgres.Container))
        {
            cacheReport["templateExists"] = await postgres.ExistsAsync(template);
            cacheReport["templateNoBrExists"] = await postgres.ExistsAsync(MigrationCache.TemplateName(hashes, skipBr: true));
            var exists = await postgres.ExistsAsync(db);
            database["exists"] = exists;
            if (exists)
            {
                var marker = await postgres.MarkerAsync(db);
                var migrations = await postgres.MigrationCountsAsync(db);
                database["tables"] = await postgres.TableCountAsync(db);
                database["marker"] = marker.Length == 0 ? null : marker;
                database["migrations"] = migrations;
                ready = containers.Values.All(up => up) && marker == Postgres.TargetMarker && migrations["e2"] > 0;
            }
        }
        else
        {
            database["exists"] = null;
            database["error"] = $"{Postgres.Container} is not running";
        }

        var processes = await ReadProcessesAsync(runner);
        var seeder = new { built = File.Exists(Path.Combine(toolingRoot, DotnetProjects.SeederDll)), stale = DotnetProjects.SeederStale(toolingRoot, backend) };
        var report = new Dictionary<string, object?>
        {
            ["db"] = db,
            ["backend"] = backend,
            ["containers"] = containers,
            ["hashes"] = hashes,
            ["cache"] = cacheReport,
            ["database"] = database,
            ["seeder"] = seeder,
            ["floci"] = await Floci.ReachableAsync(),
            ["processes"] = processes,
            ["ready"] = ready
        };
        var lines = new List<string>
        {
            database["exists"] is true
                ? $"database {db}: {database["tables"]} tables, marker={database["marker"] ?? "(none)"}, migrations={FormatMigrations()}"
                : $"database {db}: {database.GetValueOrDefault("error") ?? "missing"}",
            "containers: " + string.Join(", ", containers.Select(pair => $"{pair.Key}={(pair.Value ? "up" : "DOWN")}")),
            $"cache: e2Bundle={cacheReport["e2Bundle"]} brBundle={cacheReport["brBundle"]} template={cacheReport.GetValueOrDefault("templateExists")}",
            $"seeder: built={seeder.built} stale={seeder.stale}",
            "processes: " + (processes.Length == 0 ? "none" : string.Join(", ", processes.Select(process => $"{process.Name}:{process.Pid}")))
        };
        if (!ready)
        {
            var next = NextStep(db, containers.Values);
            report["next"] = next;
            lines.Add($"ready: false -> next: {next}");
        }
        else
        {
            lines.Add("ready: true");
        }

        output.Result(report, string.Join(Environment.NewLine, lines));
        return 0;

        string FormatMigrations() => string.Join(", ", ((Dictionary<string, int>)database["migrations"]!).Select(pair => $"{pair.Key}={pair.Value}"));
    }
}
