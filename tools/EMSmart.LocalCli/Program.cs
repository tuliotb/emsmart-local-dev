using System.Diagnostics;
using System.Text.Json;

namespace EMSmart.LocalCli;

internal sealed class CliException(string message) : Exception(message);

internal sealed class ConsoleOutput(bool json, TextWriter output, TextWriter error)
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public void Info(string message) => error.WriteLine(message);

    public void Result(object data, string human)
    {
        output.WriteLine(json ? JsonSerializer.Serialize(data, _jsonOptions) : human);
    }

    public void Error(string message)
    {
        if (json)
        {
            Result(new { ok = false, error = message }, "");
        }
        else
        {
            Info($"e2: {message}");
        }
    }
}

internal static class Program
{
    internal static string Launcher => OperatingSystem.IsWindows() ? @".\development\e2.cmd" : "./development/e2";

    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            return await RunAsync(args, Console.Out, Console.Error, cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var output = new ConsoleOutput(args.Contains("--json"), stdout, stderr);
        try
        {
            var options = CliOptions.Parse(args);
            if (options.Help)
            {
                stdout.WriteLine(CliOptions.Usage(options.Command));
                return 0;
            }

            var processes = new ProcessRunner(cancellationToken);
            if (options.Command == "sql")
            {
                return await SqlCommand.RunAsync(options, processes, output, cancellationToken);
            }
            if (options.Command == "db-drop")
            {
                return await DropScratchDatabaseAsync(options, new Postgres(processes), output);
            }
            if (options.Command is "traces" or "audit" || (options.Command == "logs" && !options.Has("--console")))
            {
                return await ObservabilityCommands.RunAsync(options, output, cancellationToken);
            }
            var toolingRoot = FindToolingRoot(AppContext.BaseDirectory) ?? FindToolingRoot(Directory.GetCurrentDirectory())
                ?? throw new CliException("Could not locate the EMSmart tooling checkout. Run the launcher from development/.");
            if (options.Command == "down")
            {
                return await new AspireStack(AspireStack.StateDirectory(), processes, output).DownAsync(toolingRoot);
            }
            if (options.Command == "status")
            {
                return await new AspireStack(AspireStack.StateDirectory(), processes, output).StatusAsync(toolingRoot, options.Json);
            }
            if (options.Command == "worker")
            {
                return await new AspireStack(AspireStack.StateDirectory(), processes, output).SwitchWorkerQueueAsync(toolingRoot, options.Target);
            }
            if (options.Command == "logs" && options.Has("--console"))
            {
                var service = options.Value("--service") ?? "api";
                var limit = options.IntegerOption("--limit", 100);
                return await new AspireStack(AspireStack.StateDirectory(), processes, output)
                    .ConsoleLogsAsync(toolingRoot, service, limit, options.Value("--grep"), options.Json);
            }
            var local = ReadLocalSettings(toolingRoot);
            options.ConfiguredDb = local?.Database;
            if (options.Command is not "build")
            {
                Postgres.RequireSafeDatabase(options.Database);
            }
            if (options.Command is "db-init" or "migrate" &&
                options.Database.StartsWith("emsmart_tpl_", StringComparison.OrdinalIgnoreCase))
            {
                throw new CliException("Database names beginning with emsmart_tpl_ are reserved for migration templates.");
            }
            if (options.Command == "clean" && !options.Has("--yes"))
            {
                throw new CliException("clean deletes seeded data from the database. Re-run with --yes to confirm.");
            }
            if (options.Command is "db-init" or "seed" or "clean")
            {
                Postgres.RequireLocalScratchDatabase(options.Database);
            }

            var backend = ResolveBackend(toolingRoot, options.Value("--backend"), local?.Backend);

            var postgres = new Postgres(processes);
            var projects = new DotnetProjects(processes, toolingRoot, backend, output, cancellationToken);
            var cache = new MigrationCache(processes, backend, toolingRoot, output);
            var floci = new Floci(backend, toolingRoot, output);
            var database = new DatabaseCommands(backend, postgres, cache, floci, output, cancellationToken);
            switch (options.Command)
            {
                case "doctor":
                    return await Doctor.RunAsync(options.Database, toolingRoot, backend, processes, postgres, cache, output);
                case "db-init":
                case "migrate":
                    return await database.RunAsync(options);
                case "build":
                    return await projects.BuildAsync(options);
                case "up" when options.Has("--detach"):
                    await projects.PreBuildForUpAsync(options);
                    return await new AspireStack(AspireStack.StateDirectory(), processes, output)
                        .UpAsync(options, backend, toolingRoot, cancellationToken);
                case "up":
                    await projects.PreBuildForUpAsync(options);
                    return await UpAsync(options, backend, toolingRoot, processes, output);
                default:
                    return await projects.SeedAsync(options, postgres);
            }
        }
        catch (Exception ex) when (ex is CliException or IOException or UnauthorizedAccessException or
                                   ArgumentException or JsonException or HttpRequestException or TimeoutException)
        {
            output.Error(ex.Message);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 130;
        }
    }

    internal sealed record LocalSettings(string? Backend, string? Database);

    internal static LocalSettings? ReadLocalSettings(string toolingRoot)
    {
        var file = Path.Combine(toolingRoot, "dev.local.json");
        if (!File.Exists(file))
        {
            return null;
        }

        return JsonSerializer.Deserialize<LocalSettings>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    internal static string ResolveBackend(string toolingRoot, string? explicitBackend, string? configuredBackend)
    {
        string[] candidates = explicitBackend is not null ? [Path.GetFullPath(explicitBackend)] :
            !string.IsNullOrWhiteSpace(configuredBackend) ? [Path.GetFullPath(configuredBackend, toolingRoot)] :
            [toolingRoot, Path.GetFullPath("../EMSmart2.0", toolingRoot), Path.GetFullPath("../ems2/master", toolingRoot)];
        return candidates.FirstOrDefault(path => File.Exists(Path.Combine(path, DotnetProjects.BuildTargets["api"])))
            ?? throw new CliException($"Could not find src/WebApi/WebAPI.csproj in {string.Join(", ", candidates)}. " +
                "Pass --backend <path> or create dev.local.json from dev.local.example.json.");
    }

    internal static string? FindToolingRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "tools", "EMSmart.LocalCli", "EMSmart.LocalCli.csproj")))
            {
                return directory.FullName;
            }
        }
        return null;
    }

    internal static string[] UpArguments(CliOptions options, string backend)
    {
        var flags = new List<string> { $"--Emsmart:Backend={Path.GetFullPath(backend)}" };
        if (options.Value("--frontend") is { } frontend)
        {
            flags.Add($"--Emsmart:Frontend={Path.GetFullPath(frontend)}");
        }
        if ((options.ExplicitDb ?? options.ConfiguredDb) is { } db)
        {
            flags.Add($"--Emsmart:Database={Postgres.RequireSafeDatabase(db)}");
        }
        if (options.Has("--only"))
        {
            flags.Add("--Emsmart:Profile=api");
        }
        if (options.Value("--worker-queue") is { } workerQueue)
        {
            flags.Add($"--Emsmart:WorkerQueueId={workerQueue}");
        }
        if (options.Value("--otel") is { } otel)
        {
            flags.Add($"--Emsmart:OtlpTarget={otel}");
        }
        if (options.Has("--no-frontend"))
        {
            flags.Add("--Emsmart:IncludeFrontend=false");
        }
        if (options.Has("--no-billing-rules"))
        {
            flags.Add("--Emsmart:IncludeBillingRules=false");
        }
        return [.. flags];
    }

    internal static string SkipMigrations(CliOptions options) => options.Has("--with-migrations") ? "false" : "true";

    private static async Task<int> UpAsync(CliOptions options, string backend, string toolingRoot,
        ProcessRunner processes, ConsoleOutput output)
    {
        var args = UpArguments(options, backend);
        var aspire = Path.Combine(toolingRoot, "development", "aspire-prototype");
        await RestoreAspireToolsAsync(processes, aspire);

        output.Info("Starting Aspire (dashboard: http://localhost:15173). Ctrl+C stops it.");
        var result = await processes.RunAsync(
            AspireStack.RunArguments(AspireStack.AppHostProjectPath(toolingRoot), args),
            toolingRoot,
            start =>
            {
                DotnetProjects.ConfigureDotnet(start);
                start.Environment["SkipMigrations"] = SkipMigrations(options);
            },
            timeoutSeconds: null, inherit: true);
        return result.ExitCode;
    }

    internal static string ValidateDropTarget(CliOptions options)
    {
        var db = options.ExplicitDb;
        if (string.IsNullOrWhiteSpace(db))
        {
            throw new CliException("db-drop requires an explicit --db <name>.");
        }
        if (!options.Has("--yes"))
        {
            throw new CliException($"db-drop permanently deletes database '{db}'. Re-run with --yes to confirm.");
        }
        if (string.Equals(db, Postgres.DefaultDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"Refusing to drop default database '{Postgres.DefaultDatabase}'.");
        }
        if (db.StartsWith("emsmart_tpl_", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException("Refusing to drop a migration template database.");
        }
        return Postgres.RequireLocalScratchDatabase(db);
    }

    private static async Task<int> DropScratchDatabaseAsync(CliOptions options, Postgres postgres, ConsoleOutput output)
    {
        var db = ValidateDropTarget(options);
        await postgres.RequireRunningAsync();
        if (!await postgres.ExistsAsync(db))
        {
            output.Result(new { ok = true, db, dropped = false, alreadyMissing = true }, $"{db}: does not exist.");
            return 0;
        }
        var marker = await postgres.MarkerAsync(db);
        if (marker != Postgres.TargetMarker)
        {
            throw new CliException($"{db} does not have the {Postgres.TargetMarker} marker. Refusing to drop it.");
        }
        await postgres.DropDatabaseAsync(db);
        output.Result(new { ok = true, db, dropped = true }, $"{db}: dropped.");
        return 0;
    }

    internal static async Task RestoreAspireToolsAsync(ProcessRunner processes, string aspire)
    {
        var restore = await processes.RunAsync(["dotnet", "tool", "restore"], aspire, timeoutSeconds: 300);
        if (!restore.Ok)
        {
            throw new CliException($"dotnet tool restore failed: {restore.ErrorOutput.Trim()}");
        }
    }

    internal static double Seconds(Stopwatch timer) => Math.Round(timer.Elapsed.TotalSeconds, 2);
    internal static string Tail(string text, int length) => text.Length > length ? text[^length..] : text;
}
