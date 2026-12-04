using System.Diagnostics;
using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal sealed record BuildDiagnostics(string[] Errors, int ErrorCount, int WarningCount);
internal sealed record BuildResult(string Target, bool Ok, double Seconds, bool SkipMigrations, string[] Errors,
    int ErrorCount, int WarningCount);

internal sealed class DotnetProjects(ProcessRunner processes, string toolingRoot, string backend, ConsoleOutput output,
    CancellationToken cancellationToken)
{
    internal const string SeederStamp = "tools/EMSmart.Seeder/obj/.e2-seeder-built.stamp";
    private const string SeederSchemaIndex = "tools/EMSmart.Seeder/obj/.e2-seeder-schema.json";
    internal const string SeederDll = "tools/EMSmart.Seeder/bin/Debug/net8.0/EMSmart.Seeder.dll";
    internal static readonly IReadOnlyDictionary<string, string> BuildTargets = new Dictionary<string, string>
    {
        ["api"] = "src/WebApi/WebAPI.csproj",
        ["worker"] = "src/WorkerApp/WorkerApp.csproj",
        ["br"] = "src/BillingRules/BillingRules.WorkerApp/BillingRules.WorkerApp.csproj",
        ["audit"] = "development/audit-inbox/AuditInbox.csproj",
        ["seeder"] = "tools/EMSmart.Seeder/EMSmart.Seeder.csproj"
    };

    private static readonly string[] _backendInputs = ["src/Domain", "src/Application", "src/Infrastructure"];
    private static readonly HashSet<string> _skipDirs = new(["bin", "obj", "node_modules", ".git"], StringComparer.OrdinalIgnoreCase);

    internal static void ConfigureDotnet(ProcessStartInfo start)
    {
        var environment = start.Environment;
        foreach (var key in environment.Keys.ToArray())
        {
            if (key.StartsWith("EMSEEDER_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase))
            {
                environment.Remove(key);
            }
        }
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        environment["DOTNET_NOLOGO"] = "1";
        environment["DOTNET_ROLL_FORWARD"] = "LatestPatch";
        environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
    }

    private static bool SeederStampMatches(string toolingRoot, string backend)
    {
        var stamp = Path.Combine(toolingRoot, SeederStamp);
        try
        {
            return string.Equals(File.ReadAllText(stamp), Path.GetFullPath(backend),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static bool SeederStale(string toolingRoot, string backend)
    {
        if (!File.Exists(Path.Combine(toolingRoot, SeederDll)) || !SeederStampMatches(toolingRoot, backend))
        {
            return true;
        }

        var stampTime = File.GetLastWriteTimeUtc(Path.Combine(toolingRoot, SeederStamp));
        var migrations = Path.GetFullPath(Path.Combine(backend, MigrationCache.E2Migrations));
        return _backendInputs.Select(root => Path.Combine(backend, root)).Append(Path.Combine(toolingRoot, "tools", "EMSmart.Seeder"))
            .Where(Directory.Exists).Any(HasNewerSource);

        bool HasNewerSource(string root)
        {
            if (Directory.EnumerateFiles(root).Any(file => Path.GetExtension(file) is ".cs" or ".csproj" &&
                    File.GetLastWriteTimeUtc(file) > stampTime))
            {
                return true;
            }
            return Directory.EnumerateDirectories(root).Where(path => !_skipDirs.Contains(Path.GetFileName(path)) &&
                Path.GetFullPath(path) != migrations &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0).Any(HasNewerSource);
        }
    }

    internal static BuildDiagnostics ParseBuildOutput(string output)
    {
        var errors = output.Split('\n').Select(line => line.Trim()).Where(line => Regex.IsMatch(line, @"\berror [A-Z]+\d+"))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new BuildDiagnostics(errors.Take(15).ToArray(), Count(@"(\d+) Error\(s\)", errors.Length), Count(@"(\d+) Warning\(s\)", 0));

        int Count(string pattern, int fallback) =>
            int.TryParse(Regex.Match(output, pattern).Groups[1].Value, out var value) ? value : fallback;
    }

    internal static bool CanSkipRestore(string project)
    {
        var assets = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
        return File.Exists(project) && File.Exists(assets) && File.GetLastWriteTimeUtc(assets) >= File.GetLastWriteTimeUtc(project);
    }

    internal static string[] BuildCommand(string project, bool withMigrations, bool noRestore, string? seederBackend = null)
    {
        string[] command = ["dotnet", "build", project, "--nologo", "-v:m",
            withMigrations ? "-p:SkipMigrations=false" : "-p:SkipMigrations=true"];
        if (seederBackend is not null)
        {
            command = [.. command, $"-p:EmsmartBackendRoot={Path.GetFullPath(seederBackend)}"];
        }
        return noRestore ? [.. command, "--no-restore"] : command;
    }

    internal static bool AuditInboxStale(string toolingRoot)
    {
        var dll = LocalStack.AuditInboxDll(toolingRoot);
        if (!File.Exists(dll))
        {
            return true;
        }
        var dllTime = File.GetLastWriteTimeUtc(dll);
        var dir = Path.Combine(toolingRoot, "development", "audit-inbox");
        return Directory.EnumerateFiles(dir).Any(file =>
            Path.GetExtension(file) is ".cs" or ".csproj" && File.GetLastWriteTimeUtc(file) > dllTime);
    }

    private async Task<BuildResult> BuildProjectAsync(string name, bool withMigrations, bool noRestore)
    {
        var seeder = name == "seeder";
        var toolingProject = seeder || name == "audit";
        var root = toolingProject ? toolingRoot : backend;
        var project = Path.Combine(root, BuildTargets[name]);
        var sameBackend = !seeder || SeederStampMatches(toolingRoot, backend);
        var stamp = Path.Combine(toolingRoot, SeederStamp);
        if (seeder && noRestore && File.Exists(stamp) && !sameBackend)
        {
            throw new CliException("Seeder needs a restore after switching backend checkouts. Omit --no-restore.");
        }
        if (seeder && File.Exists(stamp))
        {
            File.Delete(stamp);
        }
        var skipRestore = noRestore || (sameBackend && CanSkipRestore(project));
        var timer = Stopwatch.StartNew();
        var startedAt = DateTime.UtcNow;
        var result = await processes.RunAsync(BuildCommand(project, withMigrations, skipRestore, seeder ? backend : null), root, ConfigureDotnet);
        if (!result.Ok && !noRestore && skipRestore && result.Output.Contains("NETSDK1004", StringComparison.Ordinal))
        {
            result = await processes.RunAsync(BuildCommand(project, withMigrations, noRestore: false, seeder ? backend : null), root, ConfigureDotnet);
        }
        if (seeder && result.Ok)
        {
            var index = await processes.RunAsync(["dotnet", "exec", Path.Combine(toolingRoot, SeederDll), "schema-index", "--json"],
                Path.GetDirectoryName(project), ConfigureDotnet);
            var indexPath = Path.Combine(toolingRoot, SeederSchemaIndex);
            if (index.Ok)
            {
                File.WriteAllText(indexPath, index.Stdout);
            }
            else
            {
                File.Delete(indexPath);
                output.Info($"Could not index the Seeder EF model: {Program.Tail(index.ErrorOutput.Trim(), 1500)}");
            }

            File.WriteAllText(stamp, Path.GetFullPath(backend));
            File.SetLastWriteTimeUtc(stamp, startedAt);
        }
        var diagnostics = ParseBuildOutput(result.Output);
        var errors = diagnostics.Errors;
        if (!result.Ok && errors.Length == 0)
        {
            errors = result.ErrorOutput.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .TakeLast(15)
                .ToArray();
        }
        return new BuildResult(name, result.Ok, Program.Seconds(timer), !withMigrations, errors,
            diagnostics.ErrorCount, diagnostics.WarningCount);
    }

    internal static string[] UpBuildTargets(CliOptions options, IEnumerable<string>? serviceNames = null)
    {
        if (serviceNames is not null)
        {
            var mapped = new List<string>();
            foreach (var name in serviceNames)
            {
                var target = name switch
                {
                    "api" => "api",
                    "worker-app" => "worker",
                    "billing-rules-worker" => "br",
                    "audit-inbox" => "audit",
                    _ => null
                };
                if (target is not null && !mapped.Contains(target))
                {
                    mapped.Add(target);
                }
            }
            return [.. mapped];
        }

        var targets = new List<string> { "api" };
        if (!options.Has("--no-audit"))
        {
            targets.Add("audit");
        }
        if (!string.IsNullOrWhiteSpace(options.Value("--worker-queue")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Emsmart__WorkerQueueId")))
        {
            targets.Add("worker");
        }
        if ((options.Has("--with-billing-rules") || options.Has("--full")) && !options.Has("--no-billing-rules"))
        {
            targets.Add("br");
        }
        return [.. targets];
    }

    public async Task PreBuildForUpAsync(CliOptions options, IEnumerable<string>? serviceNames = null)
    {
        if (options.Has("--no-build"))
        {
            return;
        }
        var withMigrations = options.Has("--with-migrations");
        foreach (var target in UpBuildTargets(options, serviceNames))
        {
            if (target == "audit" && !AuditInboxStale(toolingRoot))
            {
                continue;
            }
            output.Info($"Pre-building {target} (SkipMigrations={Program.SkipMigrations(options)})...");
            var build = await BuildProjectAsync(target, withMigrations, noRestore: false);
            if (!build.Ok)
            {
                var detail = build.Errors.Length > 0
                    ? Environment.NewLine + string.Join(Environment.NewLine, build.Errors.Select(error => $"  {error}"))
                    : "";
                throw new CliException($"Pre-build failed for {target} ({build.ErrorCount} errors in {build.Seconds}s). Fix compile errors before running e2 up.{detail}");
            }
            output.Info($"Built {target} in {build.Seconds}s.");
        }
    }

    public async Task<int> BuildAsync(CliOptions options)
    {
        var targets = options.Target == "all" ? BuildTargets.Keys : [options.Target];
        var withMigrations = options.Has("--with-migrations");
        var builds = new List<BuildResult>();
        foreach (var target in targets)
        {
            output.Info($"Building {target} (SkipMigrations={Program.SkipMigrations(options)})...");
            using var seederLock = target == "seeder" ? await LockSeederAsync() : null;
            builds.Add(await BuildProjectAsync(target, withMigrations, options.Has("--no-restore")));
        }
        var ok = builds.All(build => build.Ok);
        var lines = builds.Select(build =>
            $"{build.Target}: {(build.Ok ? "OK" : "FAILED")} in {build.Seconds}s, {build.ErrorCount} errors, {build.WarningCount} warnings" +
            string.Concat(build.Errors.Select(error => $"{Environment.NewLine}  {error}")));
        output.Result(new { ok, builds }, string.Join(Environment.NewLine, lines));
        return ok ? 0 : 1;
    }

    internal static string ResolveRecipe(string toolingRoot, string value)
    {
        if (File.Exists(value))
        {
            return Path.GetFullPath(value);
        }
        var recipes = Path.Combine(toolingRoot, "tools", "EMSmart.Seeder", "Recipes");
        var filename = Path.GetFileNameWithoutExtension(value) + ".json";
        var match = Directory.Exists(recipes) ? Directory.EnumerateFiles(recipes, "*.json", SearchOption.AllDirectories)
            .Where(path => string.Equals(Path.GetFileName(path), filename, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).FirstOrDefault() : null;
        return match ?? throw new CliException($"Unknown recipe '{value}'. List scenarios with: {Program.Launcher} seed-list");
    }

    internal static string[] SeederArguments(CliOptions options, string toolingRoot)
    {
        List<string> args = options.Command switch
        {
            "seed" => ["run"],
            "seed-validate" => ["validate"],
            "seed-schema" => ["schema"],
            "seed-list" => ["list"],
            "clean" => ["clean", "--yes"],
            _ => throw new CliException($"Unknown Seeder command '{options.Command}'.")
        };

        if (options.Command == "seed-schema" && options.Value("--entity") is { } entity)
        {
            args.AddRange(["--entity", entity]);
        }

        if (options.Command is "seed" or "seed-validate")
        {
            var sources = CliOptions.SeedSources.Where(flag => !string.IsNullOrWhiteSpace(options.Value(flag))).ToArray();
            if (sources.Length != 1)
            {
                throw new CliException($"Pass exactly one of --spec, --spec-file, --recipe{(options.Command == "seed" ? " or --scenario" : "")}.");
            }
            var source = sources[0];
            var value = options.Value(source)!;
            args.Add(source);
            args.Add(source switch
            {
                "--recipe" => ResolveRecipe(toolingRoot, value),
                "--spec-file" => Path.GetFullPath(value),
                _ => value
            });
        }
        if (options.Command == "seed")
        {
            foreach (var flag in new[] { "--mode", "--seed" })
            {
                if (options.Value(flag) is { } value)
                {
                    args.Add(flag);
                    args.Add(value);
                }
            }
            args.AddRange(new[] { "--dry-run", "--yes" }.Where(options.Has));
        }
        if (options.Json && options.Command != "clean")
        {
            args.Add("--json");
        }
        return [.. args];
    }

    public async Task<int> SeedAsync(CliOptions options, Postgres postgres)
    {
        var args = SeederArguments(options, toolingRoot);
        if (options.Command is "seed" or "clean")
        {
            await postgres.RequireRunningAsync();
        }
        using var seederLock = await LockSeederAsync();
        if (SeederStale(toolingRoot, backend))
        {
            output.Info("Seeder is stale; building (SkipMigrations=true)...");
            var build = await BuildProjectAsync("seeder", withMigrations: false, noRestore: false);
            if (!build.Ok)
            {
                throw new CliException("Seeder build failed:\n" + string.Join(Environment.NewLine, build.Errors));
            }
        }

        // Older Seeder builds have no clean --json. Capture their output only for that command.
        var wrapClean = options.Command == "clean" && options.Json;
        var result = await processes.RunAsync(["dotnet", "exec", Path.Combine(toolingRoot, SeederDll), .. args],
            Path.Combine(toolingRoot, "tools", "EMSmart.Seeder"), start =>
            {
                ConfigureDotnet(start);
                start.Environment["EMSEEDER_CONNECTION"] = Postgres.ConnectionString(options.Database);
                var indexPath = Path.Combine(toolingRoot, SeederSchemaIndex);
                if (options.Command == "seed-schema" &&
                    File.GetLastWriteTimeUtc(indexPath) >= File.GetLastWriteTimeUtc(Path.Combine(toolingRoot, SeederDll)))
                {
                    start.Environment["EMSEEDER_SCHEMA_INDEX"] = indexPath;
                }
            }, inherit: !wrapClean);
        if (wrapClean)
        {
            if (!result.Ok)
            {
                throw new CliException(result.ErrorOutput.Trim());
            }
            output.Info(result.Output.Trim());
            output.Result(new { ok = true, db = options.Database }, "");
        }
        return result.ExitCode;
    }

    private async Task<FileStream> LockSeederAsync()
    {
        var directory = Path.GetDirectoryName(Path.Combine(toolingRoot, SeederStamp))!;
        Directory.CreateDirectory(directory);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return File.Open(Path.Combine(directory, ".e2-seeder.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromMinutes(3))
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (IOException)
            {
                throw new CliException("Timed out waiting 3m for another Seeder build or run to finish.");
            }
        }
    }
}
