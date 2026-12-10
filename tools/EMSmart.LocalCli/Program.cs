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
    internal static string Launcher => LauncherFor(Directory.GetCurrentDirectory());

    // The relative script only works from the tooling checkout; anywhere else (an E2 checkout) e2 is on PATH.
    internal static string LauncherFor(string currentDirectory)
    {
        var script = OperatingSystem.IsWindows() ? "e2.cmd" : "e2";
        return File.Exists(Path.Combine(currentDirectory, "development", script))
            ? OperatingSystem.IsWindows() ? @".\development\e2.cmd" : "./development/e2"
            : "e2";
    }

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
                return await DropScratchDatabaseAsync(options, new Postgres(processes), output, cancellationToken);
            }
            if (options.Command is "traces" or "audit" || (options.Command == "logs" && !options.Has("--console")))
            {
                return await ObservabilityCommands.RunAsync(options, output, cancellationToken);
            }
            var toolingRoot = FindToolingRoot(AppContext.BaseDirectory) ?? FindToolingRoot(Directory.GetCurrentDirectory())
                ?? throw new CliException("Could not locate the EMSmart tooling checkout. Run the launcher from development/.");
            if (options.Command == "prune")
            {
                return await PruneAsync(options, toolingRoot, ReadLocalSettings(toolingRoot), new Postgres(processes), output, cancellationToken);
            }
            if (options.Command == "down")
            {
                return await new LocalStack(LocalStack.StateDirectory(), processes, output)
                    .DownAsync(options.Has("--drop-db"), new Postgres(processes), cancellationToken);
            }
            if (options.Command == "restart")
            {
                return await new LocalStack(LocalStack.StateDirectory(), processes, output)
                    .RestartAsync(options, toolingRoot,
                        backendPath => new DotnetProjects(processes, toolingRoot, backendPath, output, cancellationToken),
                        cancellationToken);
            }
            if (options.Command == "status")
            {
                return await new LocalStack(LocalStack.StateDirectory(), processes, output).StatusAsync(options.Json);
            }
            if (options.Command == "worker")
            {
                var running = LocalStack.TryReadRunningState(LocalStack.StateDirectory());
                if (options.Has("--list"))
                {
                    var localSettings = ReadLocalSettings(toolingRoot);
                    var queueBackend = running?.Backend ?? ResolveBackend(toolingRoot, options.Value("--backend"), localSettings?.Backend);
                    var queueDb = running?.Db ?? options.ExplicitDb ?? localSettings?.Database ?? Postgres.DefaultDatabase;
                    var queues = AppEnvironment.WorkerQueues(queueBackend, queueDb)
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new { id = pair.Key, url = pair.Value })
                        .ToArray();
                    output.Result(new { ok = true, count = queues.Length, queues },
                        string.Join(Environment.NewLine, queues.Select(q => q.id)));
                    return 0;
                }
                var workerProjects = running is null ? null : new DotnetProjects(processes, toolingRoot, running.Backend, output, cancellationToken);
                return await new LocalStack(LocalStack.StateDirectory(), processes, output)
                    .SwitchWorkerQueueAsync(options.Target, workerProjects, options.Has("--no-build"), cancellationToken);
            }
            if (options.Command == "frontend")
            {
                var stop = options.Has("--stop");
                string? frontendPath = null;
                if (!stop)
                {
                    if (options.HasTarget)
                    {
                        frontendPath = options.Target;
                    }
                    else
                    {
                        var localSettings = ReadLocalSettings(toolingRoot);
                        if (!string.IsNullOrWhiteSpace(localSettings?.Frontend))
                        {
                            frontendPath = Path.GetFullPath(localSettings.Frontend, toolingRoot);
                        }
                    }
                }
                var timeout = options.Has("--wait-timeout") ? options.WaitTimeoutSeconds : Math.Max(options.WaitTimeoutSeconds, AppEnvironment.FrontendWaitTimeoutSeconds);
                return await new LocalStack(LocalStack.StateDirectory(), processes, output)
                    .SwitchFrontendAsync(frontendPath, stop, timeout, cancellationToken);
            }
            if (options.Command == "logs" && options.Has("--console"))
            {
                var service = options.Value("--service") ?? "api";
                var limit = options.IntegerOption("--limit", 100);
                return new LocalStack(LocalStack.StateDirectory(), processes, output)
                    .ConsoleLogs(service, limit, options.Value("--grep"), options.Json);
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

            var runningBackend = options.Command is "seed" or "seed-list" or "seed-schema" or "seed-validate" or "clean" or "build"
                ? LocalStack.TryReadRunningState(LocalStack.StateDirectory())?.Backend
                : null;
            var backend = ResolveBackend(toolingRoot, options.Value("--backend"), local?.Backend, runningBackend: runningBackend);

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
                case "up":
                    return await new LocalStack(LocalStack.StateDirectory(), processes, output)
                        .UpAsync(options, backend, toolingRoot, local, postgres, database, projects, cancellationToken);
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

    internal sealed record LocalSettings(string? Backend, string? Database, string? Frontend = null);

    internal static LocalSettings? ReadLocalSettings(string toolingRoot)
    {
        var file = Path.Combine(toolingRoot, "dev.local.json");
        if (!File.Exists(file))
        {
            return null;
        }

        return JsonSerializer.Deserialize<LocalSettings>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    internal static string? FindBackendInAncestors(string startDirectory)
    {
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, DotnetProjects.BuildTargets["api"])))
            {
                return directory.FullName;
            }
        }
        return null;
    }

    internal static string ResolveBackend(string toolingRoot, string? explicitBackend, string? configuredBackend,
        string? currentDirectory = null, string? runningBackend = null)
    {
        if (explicitBackend is not null)
        {
            var full = Path.GetFullPath(explicitBackend);
            if (File.Exists(Path.Combine(full, DotnetProjects.BuildTargets["api"])))
            {
                return full;
            }
            throw new CliException($"Could not find src/WebApi/WebAPI.csproj in {full}. Pass --backend <path>.");
        }

        if (FindBackendInAncestors(currentDirectory ?? Directory.GetCurrentDirectory()) is { } cwdBackend)
        {
            return cwdBackend;
        }

        if (!string.IsNullOrWhiteSpace(runningBackend) &&
            File.Exists(Path.Combine(runningBackend, DotnetProjects.BuildTargets["api"])))
        {
            return Path.GetFullPath(runningBackend);
        }

        string[] candidates = !string.IsNullOrWhiteSpace(configuredBackend)
            ? [Path.GetFullPath(configuredBackend, toolingRoot)]
            : [toolingRoot, Path.GetFullPath("../EMSmart2.0", toolingRoot)];
        return candidates.FirstOrDefault(path => File.Exists(Path.Combine(path, DotnetProjects.BuildTargets["api"])))
            ?? throw new CliException($"Could not find src/WebApi/WebAPI.csproj in {string.Join(", ", candidates)}. " +
                "Run from inside an EMSmart2.0 checkout, pass --backend <path>, or create dev.local.json from dev.local.example.json.");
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

    internal static string SkipMigrations(CliOptions options) => options.Has("--with-migrations") ? "false" : "true";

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

    private static async Task<int> DropScratchDatabaseAsync(
        CliOptions options, Postgres postgres, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var db = ValidateDropTarget(options);
        await postgres.RequireRunningAsync();
        if (!await postgres.ExistsAsync(db))
        {
            var cleanedQueues = await Floci.DeleteScopedQueuesAsync(db, cancellationToken);
            output.Result(
                new { ok = true, db, dropped = false, alreadyMissing = true, deletedQueues = cleanedQueues.Length },
                $"{db}: does not exist." + (cleanedQueues.Length > 0 ? $" Deleted {cleanedQueues.Length} Floci queue(s)." : ""));
            return 0;
        }
        var marker = await postgres.MarkerAsync(db);
        if (marker != Postgres.TargetMarker)
        {
            throw new CliException($"{db} does not have the {Postgres.TargetMarker} marker. Refusing to drop it.");
        }
        await postgres.DropDatabaseAsync(db);
        var deletedQueues = await Floci.DeleteScopedQueuesAsync(db, cancellationToken);
        output.Result(
            new { ok = true, db, dropped = true, deletedQueues = deletedQueues.Length },
            $"{db}: dropped." + (deletedQueues.Length > 0 ? $" Deleted {deletedQueues.Length} Floci queue(s)." : ""));
        return 0;
    }

    private static async Task<int> PruneAsync(
        CliOptions options, string toolingRoot, LocalSettings? local, Postgres postgres,
        ConsoleOutput output, CancellationToken cancellationToken)
    {
        var dryRun = options.Has("--dry-run");
        await postgres.RequireRunningAsync();
        var databases = await postgres.ListDatabasesAsync();

        var keepTemplates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? resolvedBackend = null;
        try
        {
            resolvedBackend = ResolveBackend(toolingRoot, options.Value("--backend"), local?.Backend);
            var hashes = MigrationCache.Hashes(resolvedBackend);
            keepTemplates.Add(MigrationCache.TemplateName(hashes, skipBr: false));
            keepTemplates.Add(MigrationCache.TemplateName(hashes, skipBr: true));
        }
        catch (CliException)
        {
            // Without a resolved backend, keep all template DBs rather than guessing which are active.
        }

        var staleTemplates = resolvedBackend is null
            ? Array.Empty<string>()
            : databases
                .Where(db => db.StartsWith("emsmart_tpl_", StringComparison.OrdinalIgnoreCase) && !keepTemplates.Contains(db))
                .ToArray();

        var localQueueUrls = await Floci.ListLocalQueueUrlsAsync(cancellationToken);
        var orphanedQueueUrls = Floci.FindOrphanedQueueUrls(localQueueUrls, databases);

        if (!dryRun)
        {
            foreach (var template in staleTemplates)
            {
                await postgres.DropDatabaseAsync(template);
            }
            if (orphanedQueueUrls.Length > 0)
            {
                await Floci.DeleteQueueUrlsAsync(orphanedQueueUrls, cancellationToken);
            }
        }

        var orphanedQueueNames = orphanedQueueUrls.Select(url => url.Split('/')[^1]).ToArray();
        var verb = dryRun ? "Would prune" : "Pruned";
        output.Result(
            new
            {
                ok = true,
                dryRun,
                staleTemplates,
                keptTemplates = keepTemplates.Order(StringComparer.Ordinal).ToArray(),
                orphanedQueues = orphanedQueueNames,
                prunedTemplateCount = staleTemplates.Length,
                prunedQueueCount = orphanedQueueNames.Length
            },
            $"{verb} {staleTemplates.Length} stale template DB(s) and {orphanedQueueNames.Length} orphaned Floci queue(s).");
        return 0;
    }

    internal static double Seconds(Stopwatch timer) => Math.Round(timer.Elapsed.TotalSeconds, 2);
    internal static string Tail(string text, int length) => text.Length > length ? text[^length..] : text;
}
