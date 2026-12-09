using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace EMSmart.LocalCli;

internal sealed record ServiceRecord(string Name, int Pid, string? Url, string? HealthUrl, string LogPath, string? QueueId = null);

internal sealed record StackState(string Backend, string Db, DateTimeOffset StartedAt, ServiceRecord[] Services,
    bool PublishAuditLogs = true, Dictionary<string, string>? EnvOverrides = null, string? FrontendPath = null);

internal sealed record RestartPlan(
    ServiceSpec[] SpecsToStart,
    ServiceRecord[] ServicesToStop,
    ServiceRecord[] KeptServices,
    Dictionary<string, string> EnvOverrides,
    bool PublishAuditLogs,
    string? FrontendPath);

internal sealed record ServiceSpec(string Name, string[] Command, string WorkingDirectory, IReadOnlyDictionary<string, string> Environment,
    int? Port, string? Url, string? HealthUrl, string? QueueId = null);

internal sealed record PortListener(int Port, int Pid, string Command);

internal sealed class LocalStack(string stateDirectory, ProcessRunner processes, ConsoleOutput output,
    Func<int[], bool>? portsInUse = null, Func<int[], PortListener[]>? portListeners = null)
{
    private const string ApiUrl = "http://127.0.0.1:5001";
    private const string AuditInboxUrl = "http://127.0.0.1:5088";
    private const string BillingRulesUrl = "http://127.0.0.1:5002";
    // Not localhost: the local-full-stack guard deletes the token cookies on its host, and cookies
    // ignore ports, so localhost would log out a normal `yarn start` session.
    private const string FrontendUrl = "http://127.0.0.1:4200";
    // Includes the first image pull (about 3 GB, mostly otel-lgtm), which can take minutes.
    private const int ComposeTimeoutSeconds = 900;
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(250);
    private readonly string _statePath = Path.Combine(stateDirectory, "stack.json");
    private readonly string _logsDirectory = Path.Combine(stateDirectory, "logs");
    private readonly Func<int[], bool> _portsInUse = portsInUse ?? PortsInUse;
    private readonly Func<int[], PortListener[]> _portListeners = portListeners ?? (portsInUse is null ? ProbePortListeners : _ => []);

    internal static string StateDirectory()
    {
        var migrations = Path.TrimEndingDirectorySeparator(MigrationCache.DefaultDirectory());
        return Path.GetDirectoryName(migrations) ?? migrations;
    }

    internal static string ApiDll(string backend) =>
        Path.Combine(backend, "src", "WebApi", "bin", "Debug", "net8.0", "EMSmartApi.WebApi.dll");

    internal static string WorkerDll(string backend) =>
        Path.Combine(backend, "src", "WorkerApp", "bin", "Debug", "net8.0", "WorkerApp.dll");

    internal static string BillingRulesDll(string backend) =>
        Path.Combine(backend, "src", "BillingRules", "BillingRules.WorkerApp", "bin", "Debug", "net8.0", "BillingRules.WorkerApp.dll");

    internal static string AuditInboxDll(string toolingRoot) =>
        Path.Combine(toolingRoot, "development", "audit-inbox", "bin", "Debug", "net8.0", "AuditInbox.dll");

    internal static string? ResolveFrontendPath(CliOptions options, string toolingRoot, string backend, Program.LocalSettings? local)
    {
        if (options.Has("--no-frontend"))
        {
            return null;
        }
        var explicitPath = options.Value("--frontend");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }
        if (!options.Has("--full"))
        {
            return null;
        }
        if (!string.IsNullOrWhiteSpace(local?.Frontend))
        {
            return Path.GetFullPath(local.Frontend, toolingRoot);
        }
        var backendLocal = Program.ReadLocalSettings(backend);
        if (!string.IsNullOrWhiteSpace(backendLocal?.Frontend))
        {
            return Path.GetFullPath(backendLocal.Frontend, backend);
        }
        return null;
    }

    internal static ServiceSpec[] PlanServices(CliOptions options, string backend, string toolingRoot, string db, Program.LocalSettings? local)
    {
        var includeAudit = !options.Has("--no-audit");
        var workerQueue = options.Value("--worker-queue") is { Length: > 0 } q
            ? q
            : Environment.GetEnvironmentVariable("Emsmart__WorkerQueueId") is { Length: > 0 } envQ
                ? envQ
                : null;
        var includeBr = (options.Has("--with-billing-rules") || options.Has("--full")) && !options.Has("--no-billing-rules");
        var frontendPath = ResolveFrontendPath(options, toolingRoot, backend, local);
        var envOverrides = CliOptions.ParseEnvironmentOverrides(options);

        var specs = new List<ServiceSpec>();
        if (includeAudit)
        {
            specs.Add(new ServiceSpec(
                "audit-inbox",
                ["dotnet", AuditInboxDll(toolingRoot)],
                Path.Combine(toolingRoot, "development", "audit-inbox"),
                AppEnvironment.BuildAuditInboxEnvironment(backend, db),
                AppEnvironment.AuditInboxPort,
                AuditInboxUrl,
                $"{AuditInboxUrl}/health"));
        }

        var apiDir = Path.Combine(backend, "src", "WebApi");
        specs.Add(new ServiceSpec(
            "api",
            ["dotnet", ApiDll(backend)],
            apiDir,
            AppEnvironment.BuildAppEnvironment("api", backend, apiDir, db, AppEnvironment.ApiPort, includeAudit, overrides: envOverrides),
            AppEnvironment.ApiPort,
            ApiUrl,
            $"{ApiUrl}/_health/ready"));

        if (workerQueue is not null)
        {
            AppEnvironment.RequireValidWorkerQueue(backend, db, workerQueue);
            var workerDir = Path.Combine(backend, "src", "WorkerApp");
            specs.Add(new ServiceSpec(
                "worker-app",
                ["dotnet", WorkerDll(backend)],
                workerDir,
                AppEnvironment.BuildAppEnvironment("worker-app", backend, workerDir, db, port: null, includeAudit, workerQueue, envOverrides),
                Port: null,
                Url: null,
                HealthUrl: null,
                QueueId: workerQueue));
        }

        if (includeBr)
        {
            var brDir = Path.Combine(backend, "src", "BillingRules", "BillingRules.WorkerApp");
            specs.Add(new ServiceSpec(
                "billing-rules-worker",
                ["dotnet", BillingRulesDll(backend)],
                brDir,
                AppEnvironment.BuildAppEnvironment("billing-rules-worker", backend, brDir, db, AppEnvironment.BillingRulesPort, includeAudit, overrides: envOverrides),
                AppEnvironment.BillingRulesPort,
                BillingRulesUrl,
                $"{BillingRulesUrl}/_health/ready"));
        }

        if (frontendPath is not null)
        {
            specs.Add(PlanFrontendSpec(frontendPath));
        }

        return [.. specs];
    }

    internal static ServiceSpec PlanFrontendSpec(
        string frontendPath,
        Func<string, string?>? getEnv = null,
        Func<string, string?>? readNodeVersion = null)
    {
        var fullPath = Path.GetFullPath(frontendPath);
        var nodeExe = ResolveNodeExecutable(fullPath, getEnv, readNodeVersion);
        var ngJs = Path.Combine(fullPath, "node_modules", "@angular", "cli", "bin", "ng.js");
        if (!File.Exists(ngJs))
        {
            var installHint = FrontendInstallCommand(fullPath);
            throw new CliException($"Could not find Angular CLI at '{ngJs}'. Run '{installHint}' in '{fullPath}' first.");
        }

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Path.IsPathRooted(nodeExe) && Path.GetDirectoryName(nodeExe) is { Length: > 0 } nodeDir)
        {
            var ambientPath = (getEnv ?? Environment.GetEnvironmentVariable)("PATH") ?? "";
            env["PATH"] = string.IsNullOrEmpty(ambientPath) ? nodeDir : $"{nodeDir}{Path.PathSeparator}{ambientPath}";
        }

        return new ServiceSpec(
            "frontend",
            [nodeExe, "--max-old-space-size=8192", ngJs, "serve", "--configuration", "local-full-stack"],
            fullPath,
            env,
            AppEnvironment.FrontendPort,
            FrontendUrl,
            $"http://127.0.0.1:{AppEnvironment.FrontendPort}/");
    }

    internal static string FrontendInstallCommand(string frontendPath)
    {
        if (File.Exists(Path.Combine(frontendPath, "yarn.lock")))
        {
            return "yarn install";
        }
        if (File.Exists(Path.Combine(frontendPath, "pnpm-lock.yaml")))
        {
            return "pnpm install";
        }
        return "npm install";
    }

    internal static string ResolveNodeExecutable(
        string frontendPath,
        Func<string, string?>? getEnv = null,
        Func<string, string?>? readNodeVersion = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrideBin = env("E2_NODE_BIN")?.Trim();
        var nodeExe = string.IsNullOrEmpty(overrideBin) ? "node" : overrideBin;
        if (Path.IsPathRooted(nodeExe) && !File.Exists(nodeExe))
        {
            throw new CliException($"E2_NODE_BIN points to '{nodeExe}', which does not exist.");
        }

        var nvmrcPath = Path.Combine(frontendPath, ".nvmrc");
        var requested = File.Exists(nvmrcPath)
            ? File.ReadAllText(nvmrcPath).Trim().TrimStart('v', 'V')
            : null;
        var expectedMajor = ParseMajorVersion(requested);

        var actual = (readNodeVersion ?? ReadNodeVersion)(nodeExe)?.Trim();
        if (string.IsNullOrEmpty(actual))
        {
            var expectedHint = expectedMajor is int m ? $"Node {m} (from .nvmrc)" : "Node.js";
            throw new CliException($"Could not run '{nodeExe} -v'. Install {expectedHint} on PATH or set E2_NODE_BIN.");
        }
        if (expectedMajor is int requiredMajor && ParseMajorVersion(actual) is int actualMajor && actualMajor != requiredMajor)
        {
            throw new CliException(
                $"Frontend expects Node {requiredMajor} (from .nvmrc), but '{nodeExe}' is {actual}. " +
                "Switch versions (for example 'fnm use' or 'nvm use') or set E2_NODE_BIN.");
        }

        return nodeExe;
    }

    internal static int? ParseMajorVersion(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return null;
        }
        var trimmed = versionText.Trim().TrimStart('v', 'V');
        var dot = trimmed.IndexOf('.');
        var majorText = dot >= 0 ? trimmed[..dot] : trimmed;
        return int.TryParse(majorText, out var major) && major > 0 ? major : null;
    }

    private static string? ReadNodeVersion(string nodeExe)
    {
        try
        {
            var start = new ProcessStartInfo(nodeExe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("-v");
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }
            var stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000) || process.ExitCode != 0)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore timeout cleanup errors.
                }
                return null;
            }
            return stdout.Trim();
        }
        catch
        {
            return null;
        }
    }

    public async Task<int> UpAsync(CliOptions options, string backend, string toolingRoot, Program.LocalSettings? local,
        Postgres postgres, DatabaseCommands database, DotnetProjects projects, CancellationToken cancellationToken)
    {
        var totalTimer = Stopwatch.StartNew();
        var db = options.Database;
        var envOverrides = CliOptions.ParseEnvironmentOverrides(options);
        AppEnvironment.ValidateFeatureOverrides(backend, envOverrides, output);
        var specs = PlanServices(options, backend, toolingRoot, db, local);
        var ports = specs.Where(s => s.Port is int).Select(s => s.Port!.Value).ToArray();
        // Fail fast on occupied ports, an active stack, or missing backend prerequisites before Docker/DB/build.
        EnsureNotRunning(ports);
        var backendIssues = Doctor.FindBackendIssues(backend);
        if (backendIssues.Length > 0)
        {
            throw new CliException(string.Join(Environment.NewLine, backendIssues));
        }

        await EnsureContainersRunningAsync(toolingRoot, postgres, cancellationToken);
        await Floci.EnsureWorkerTablesAsync(cancellationToken);
        var dbInitSeconds = await EnsureDatabaseInitializedAsync(options, db, postgres, database, cancellationToken);
        if (dbInitSeconds == 0)
        {
            await database.Floci.ConfigureBucketNotificationsAsync(db, cancellationToken);
        }

        var buildTimer = Stopwatch.StartNew();
        await projects.PreBuildForUpAsync(options, specs.Select(s => s.Name).ToArray());
        var buildSeconds = Program.Seconds(buildTimer);

        foreach (var spec in specs.Where(s => s.Command[0] == "dotnet"))
        {
            var dll = spec.Command[1];
            if (!File.Exists(dll))
            {
                throw new CliException($"Missing built assembly '{dll}'. Re-run without --no-build.");
            }
        }

        if (options.Has("--detach"))
        {
            return await UpDetachedAsync(options, backend, db, specs, ports, envOverrides, totalTimer, dbInitSeconds, buildSeconds, cancellationToken);
        }
        return await UpForegroundAsync(options, backend, db, specs, ports, envOverrides, cancellationToken);
    }

    private async Task EnsureContainersRunningAsync(string toolingRoot, Postgres postgres, CancellationToken cancellationToken)
    {
        var docker = await postgres.ProbeDockerAsync();
        if (!docker.Available)
        {
            var detail = string.IsNullOrWhiteSpace(docker.Error) ? "" : $" ({Program.Tail(docker.Error, 300)})";
            throw new CliException($"Docker is not running. Start Docker Desktop / Docker Engine first.{detail}");
        }
        if (docker.ContainerPorts.ContainsKey(Doctor.LegacyLocalStackContainer))
        {
            throw new CliException(
                $"Legacy E2 container '{Doctor.LegacyLocalStackContainer}' is running and holds port 4566 (conflicts with Floci). " +
                $"Stop it first (for example: docker rm -f {Doctor.LegacyLocalStackContainer}), then re-run e2 up.");
        }

        var otelMissingLoki = docker.ContainerPorts.TryGetValue(Doctor.OtelContainer, out var otelPorts) &&
            !otelPorts.Contains(":3100->", StringComparison.Ordinal);
        var allRequiredUp = Doctor.RequiredContainers.All(docker.ContainerPorts.ContainsKey);
        if (allRequiredUp && !otelMissingLoki)
        {
            return;
        }

        var composeFile = Path.Combine(toolingRoot, "development", "local-development", "docker-compose.yml");
        if (!allRequiredUp)
        {
            output.Info("Starting local Docker containers (Postgres, Redis, Floci, Grafana/Loki/Tempo); the first run downloads about 3 GB of images...");
            var result = await processes.RunAsync(["docker", "compose", "-f", composeFile, "up", "-d"], toolingRoot, timeoutSeconds: ComposeTimeoutSeconds);
            if (!result.Ok)
            {
                throw new CliException($"docker compose up failed (exit {result.ExitCode}): {Program.Tail(result.Output.Trim(), 1500)}");
            }
        }
        if (otelMissingLoki)
        {
            output.Info("Recreating local-development-otel-1 from local compose to expose Loki port 3100...");
            var recreate = await processes.RunAsync(
                ["docker", "compose", "-f", composeFile, "up", "-d", "--force-recreate", "otel"],
                toolingRoot, timeoutSeconds: ComposeTimeoutSeconds);
            if (!recreate.Ok)
            {
                throw new CliException($"Failed to recreate otel container with port 3100 (exit {recreate.ExitCode}): {Program.Tail(recreate.Output.Trim(), 1500)}");
            }
        }

        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(30))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await postgres.ExistsAsync("postgres"))
                {
                    return;
                }
            }
            catch (CliException)
            {
                // Postgres is still booting.
            }
            await Task.Delay(500, cancellationToken);
        }
        throw new CliException("Postgres container started but did not become ready within 30s.");
    }

    private async Task<double> EnsureDatabaseInitializedAsync(CliOptions options, string db, Postgres postgres, DatabaseCommands database, CancellationToken cancellationToken)
    {
        if (await postgres.ExistsAsync(db) && await postgres.HasTablesAsync(db))
        {
            return 0;
        }
        Postgres.RequireLocalScratchDatabase(db);
        var timer = Stopwatch.StartNew();
        output.Info($"Database '{db}' does not exist yet; running db-init...");
        var initOptions = CliOptions.Parse(["db-init", "--db", db]);
        var quietOutput = new ConsoleOutput(json: false, TextWriter.Null, Console.Error);
        var initRunner = new DatabaseCommands(database.Backend, postgres, database.Cache, database.Floci, quietOutput, cancellationToken);
        await initRunner.RunAsync(initOptions);
        var elapsed = Program.Seconds(timer);
        output.Info($"Database '{db}' ready in {elapsed}s.");
        return elapsed;
    }

    private async Task<int> UpDetachedAsync(CliOptions options, string backend, string db, ServiceSpec[] specs, int[] ports,
        Dictionary<string, string> envOverrides, Stopwatch totalTimer, double dbInitSeconds, double buildSeconds,
        CancellationToken cancellationToken)
    {
        using var stackLock = Lock();
        EnsureNotRunning(ports);
        File.Delete(_statePath);
        Directory.CreateDirectory(_logsDirectory);

        var timer = Stopwatch.StartNew();
        var started = new List<ServiceRecord>();
        var publishAudit = specs.Any(s => s.Name == "audit-inbox");
        var storedOverrides = envOverrides.Count > 0 ? envOverrides : null;
        var frontendPath = specs.FirstOrDefault(s => s.Name == "frontend")?.WorkingDirectory;
        try
        {
            foreach (var spec in specs)
            {
                var logPath = LogPathFor(spec.Name);
                var pid = StartDetachedProcess(spec, logPath);
                started.Add(new ServiceRecord(spec.Name, pid, spec.Url, spec.HealthUrl, logPath, spec.QueueId));
            }

            var state = new StackState(Path.GetFullPath(backend), db, DateTimeOffset.UtcNow, [.. started], publishAudit, storedOverrides, frontendPath);
            WriteState(state);

            var timeout = TimeSpan.FromSeconds(options.WaitTimeoutSeconds);
            foreach (var record in started)
            {
                if (record.HealthUrl is not null)
                {
                    await WaitForHttpReadyAsync(record, timeout, cancellationToken);
                }
                else
                {
                    await WaitForAliveAsync(record, TimeSpan.FromMilliseconds(1500), cancellationToken);
                }
            }
        }
        catch
        {
            StopRecords(started);
            File.Delete(_statePath);
            throw;
        }

        var readySeconds = Program.Seconds(timer);
        var totalSeconds = Program.Seconds(totalTimer);
        var api = started.First(s => s.Name == "api");
        var worker = started.FirstOrDefault(s => s.Name == "worker-app");
        var audit = started.FirstOrDefault(s => s.Name == "audit-inbox");
        var timing = totalSeconds > readySeconds + 0.5
            ? $"ready {readySeconds}s, total {totalSeconds}s"
            : $"in {readySeconds}s";
        var summary = $"API ready at {api.Url} ({timing}, db={db}" +
            (worker is not null ? $", worker={worker.QueueId}" : "") +
            (audit is not null ? $", audit={audit.Url}" : "") +
            (storedOverrides is not null ? $", overrides={storedOverrides.Count}" : "") +
            ").";
        output.Result(new
        {
            ok = true,
            url = api.Url,
            swaggerUrl = $"{api.Url}/v1/swagger/specification.json",
            auditUrl = audit?.Url,
            db,
            backend = Path.GetFullPath(backend),
            workerQueue = worker?.QueueId,
            readySeconds,
            totalSeconds,
            dbInitSeconds,
            buildSeconds,
            envOverrides = storedOverrides,
            services = started.Select(s => new { s.Name, s.Pid, s.Url, s.QueueId, s.LogPath })
        }, summary);
        return 0;
    }

    private async Task<int> UpForegroundAsync(CliOptions options, string backend, string db, ServiceSpec[] specs, int[] ports,
        Dictionary<string, string> envOverrides, CancellationToken cancellationToken)
    {
        using (var stackLock = Lock())
        {
            EnsureNotRunning(ports);
            File.Delete(_statePath);
            Directory.CreateDirectory(_logsDirectory);
        }

        var children = new List<(ServiceRecord Record, Process Process, StreamWriter Log)>();
        var publishAudit = specs.Any(s => s.Name == "audit-inbox");
        var storedOverrides = envOverrides.Count > 0 ? envOverrides : null;
        var frontendPath = specs.FirstOrDefault(s => s.Name == "frontend")?.WorkingDirectory;
        var writeLock = new object();
        try
        {
            foreach (var spec in specs)
            {
                var logPath = LogPathFor(spec.Name);
                var writer = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                var process = StartForegroundProcess(spec, line =>
                {
                    lock (writeLock)
                    {
                        writer.WriteLine(line);
                        Console.Error.WriteLine($"[{spec.Name}] {line}");
                    }
                });
                children.Add((new ServiceRecord(spec.Name, process.Id, spec.Url, spec.HealthUrl, logPath, spec.QueueId), process, writer));
            }

            var records = children.Select(c => c.Record).ToArray();
            WriteState(new StackState(Path.GetFullPath(backend), db, DateTimeOffset.UtcNow, records, publishAudit, storedOverrides, frontendPath));

            var timeout = TimeSpan.FromSeconds(options.WaitTimeoutSeconds);
            foreach (var record in records)
            {
                if (record.HealthUrl is not null)
                {
                    await WaitForHttpReadyAsync(record, timeout, cancellationToken);
                }
            }

            output.Info($"Local stack ready (db={db}, api={ApiUrl}" +
                (publishAudit ? $", audit={AuditInboxUrl}" : "") +
                "). Ctrl+C stops all services.");

            var exitTasks = children.Select(c => c.Process.WaitForExitAsync(cancellationToken)).ToArray();
            var completed = await Task.WhenAny(exitTasks);
            var index = Array.IndexOf(exitTasks, completed);
            if (index >= 0)
            {
                var exited = children[index];
                var code = exited.Process.HasExited ? exited.Process.ExitCode : 1;
                output.Info($"Service '{exited.Record.Name}' exited unexpectedly (code {code}).");
                return code == 0 ? 1 : code;
            }
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            output.Info("Stopping local services...");
            foreach (var (record, process, writer) in children)
            {
                StopProcess(process);
                process.Dispose();
                writer.Dispose();
            }
            File.Delete(_statePath);
        }
    }

    public async Task<int> DownAsync(bool dropDb, Postgres postgres, CancellationToken cancellationToken = default)
    {
        using var stackLock = Lock();
        var state = ReadState();
        var timer = Stopwatch.StartNew();
        var activePorts = state?.Services.Where(s => s.Url is not null).Select(s => new Uri(s.Url!).Port).Distinct().ToArray()
            ?? [AppEnvironment.ApiPort, AppEnvironment.AuditInboxPort, AppEnvironment.BillingRulesPort];

        if (state is null)
        {
            if (_portsInUse(activePorts))
            {
                throw new CliException($"Ports ({string.Join(", ", activePorts)}) are in use without a recorded stack. Stop the running process manually.");
            }
            output.Result(new { ok = true, alreadyStopped = true }, "Local stack is already stopped.");
            return 0;
        }

        StopRecords(state.Services);
        File.Delete(_statePath);

        var wait = Stopwatch.StartNew();
        while (_portsInUse(activePorts) && wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(_pollInterval);
        }
        var portsFree = !_portsInUse(activePorts);

        var droppedDb = false;
        var deletedQueues = 0;
        if (dropDb)
        {
            var dropOptions = CliOptions.Parse(["db-drop", "--db", state.Db, "--yes"]);
            var validated = Program.ValidateDropTarget(dropOptions);
            await postgres.RequireRunningAsync();
            if (await postgres.ExistsAsync(validated))
            {
                var marker = await postgres.MarkerAsync(validated);
                if (marker != Postgres.TargetMarker)
                {
                    throw new CliException($"{validated} does not have the {Postgres.TargetMarker} marker. Refusing to drop it.");
                }
                await postgres.DropDatabaseAsync(validated);
                droppedDb = true;
            }
            deletedQueues = (await Floci.DeleteScopedQueuesAsync(validated, cancellationToken)).Length;
        }

        var elapsedSeconds = Program.Seconds(timer);
        output.Result(new
        {
            ok = true,
            stopped = state.Services.Select(s => new { s.Name, s.Pid }),
            db = state.Db,
            droppedDb,
            deletedQueues,
            elapsedSeconds,
            portsFree
        }, $"Stopped {state.Services.Length} service(s) in {elapsedSeconds}s." +
            (droppedDb ? $" Dropped database '{state.Db}'." : "") +
            (deletedQueues > 0 ? $" Deleted {deletedQueues} Floci queue(s)." : "") +
            (portsFree ? "" : " Some ports are still releasing."));
        return 0;
    }

    public async Task<int> StatusAsync(bool json)
    {
        var state = ReadState();
        if (state is null)
        {
            int[] defaultPorts = [AppEnvironment.ApiPort, AppEnvironment.AuditInboxPort, AppEnvironment.BillingRulesPort, AppEnvironment.FrontendPort];
            var unmanaged = _portsInUse(defaultPorts) ? _portListeners(defaultPorts) : [];
            if (unmanaged.Length > 0)
            {
                var summary = string.Join(", ", unmanaged.Select(FormatListener));
                output.Result(
                    new { ok = true, running = false, services = Array.Empty<object>(), unmanagedListeners = unmanaged },
                    $"Local stack is not managed by e2, but unmanaged listener(s) hold: {summary}.");
                return 0;
            }
            output.Result(new { ok = true, running = false, services = Array.Empty<object>(), unmanagedListeners = Array.Empty<object>() }, "Local stack is not running.");
            return 0;
        }

        var items = new List<object>();
        var lines = new List<string> { $"db: {state.Db}  backend: {state.Backend}  started: {state.StartedAt:HH:mm:ss}Z" };
        if (state.EnvOverrides is { Count: > 0 })
        {
            lines.Add("overrides: " + string.Join(", ", state.EnvOverrides.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")));
        }
        using var http = CreateHealthClient(TimeSpan.FromSeconds(2));
        foreach (var service in state.Services)
        {
            var alive = IsProcessAlive(service.Pid);
            var healthy = alive && (service.HealthUrl is null || await IsHealthyAsync(http, service.HealthUrl));
            var status = !alive ? "stopped" : (healthy ? "healthy" : "unhealthy");
            items.Add(new { service.Name, service.Pid, status, service.Url, service.QueueId, service.LogPath });
            lines.Add($"  {service.Name,-22} {status,-10} pid={service.Pid}" +
                (service.Url is not null ? $"  {service.Url}" : "") +
                (service.QueueId is not null ? $"  queue={service.QueueId}" : ""));
        }

        var running = state.Services.Any(s => IsProcessAlive(s.Pid));
        var swaggerUrl = state.Services.FirstOrDefault(s => s.Name == "api")?.Url is { } apiUrl
            ? $"{apiUrl}/v1/swagger/specification.json"
            : null;
        output.Result(new { ok = true, running, db = state.Db, backend = state.Backend, swaggerUrl, startedAt = state.StartedAt, envOverrides = state.EnvOverrides, services = items },
            string.Join(Environment.NewLine, lines));
        return 0;
    }

    public async Task<int> SwitchWorkerQueueAsync(string queueId, DotnetProjects? projects, bool noBuild, CancellationToken cancellationToken)
    {
        using var stackLock = Lock();
        var state = ReadState() ?? throw new CliException("No local stack is running. Start one first with e2 up --detach.");
        AppEnvironment.RequireValidWorkerQueue(state.Backend, state.Db, queueId);

        var timer = Stopwatch.StartNew();
        var dll = WorkerDll(state.Backend);
        if (projects is not null && (!noBuild || !File.Exists(dll)))
        {
            await projects.PreBuildForUpAsync(CliOptions.Parse(["up"]), ["worker-app"]);
        }
        if (!File.Exists(dll))
        {
            throw new CliException($"Missing built assembly '{dll}'. Run e2 build worker or omit --no-build.");
        }

        var existing = state.Services.FirstOrDefault(s => s.Name == "worker-app");
        if (existing is not null)
        {
            StopRecords([existing]);
        }

        var workerDir = Path.Combine(state.Backend, "src", "WorkerApp");
        var spec = new ServiceSpec(
            "worker-app",
            ["dotnet", dll],
            workerDir,
            AppEnvironment.BuildAppEnvironment("worker-app", state.Backend, workerDir, state.Db, port: null, state.PublishAuditLogs, queueId, state.EnvOverrides),
            Port: null,
            Url: null,
            HealthUrl: null,
            QueueId: queueId);

        Directory.CreateDirectory(_logsDirectory);
        var logPath = LogPathFor("worker-app");
        var pid = StartDetachedProcess(spec, logPath);
        var record = new ServiceRecord("worker-app", pid, Url: null, HealthUrl: null, logPath, queueId);
        await WaitForAliveAsync(record, TimeSpan.FromMilliseconds(1500), cancellationToken);

        var updated = state.Services.Where(s => s.Name != "worker-app").Append(record).ToArray();
        WriteState(state with { Services = updated });

        var elapsedSeconds = Program.Seconds(timer);
        output.Result(new { ok = true, workerQueue = queueId, queueId, pid, logPath, elapsedSeconds },
            $"Switched worker-app to '{queueId}' (pid {pid}) in {elapsedSeconds}s.");
        return 0;
    }

    public async Task<int> SwitchFrontendAsync(string? frontendPath, bool stop, int waitTimeoutSeconds, CancellationToken cancellationToken)
    {
        using var stackLock = Lock();
        var state = ReadState() ?? throw new CliException("No local stack is running. Start one first with e2 up --detach.");
        var timer = Stopwatch.StartNew();

        if (stop)
        {
            var runningFrontend = state.Services.FirstOrDefault(s => s.Name == "frontend");
            if (runningFrontend is null)
            {
                output.Result(new { ok = true, stopped = false }, "Frontend is not running in the managed stack.");
                return 0;
            }

            StopRecords([runningFrontend]);
            var remaining = state.Services.Where(s => s.Name != "frontend").ToArray();
            WriteState(state with { Services = remaining, FrontendPath = null });
            var elapsed = Program.Seconds(timer);
            output.Result(new { ok = true, stopped = true, pid = runningFrontend.Pid, elapsedSeconds = elapsed },
                $"Stopped frontend (pid {runningFrontend.Pid}) in {elapsed}s.");
            return 0;
        }

        if (string.IsNullOrWhiteSpace(frontendPath))
        {
            throw new CliException("frontend requires a checkout path (for example: e2 frontend ../EMSmart2.0-Client-Application) or --stop.");
        }

        // Validate node_modules and resolve Node before touching any running frontend.
        var spec = PlanFrontendSpec(frontendPath);
        var existing = state.Services.FirstOrDefault(s => s.Name == "frontend");
        if (existing is not null)
        {
            StopRecords([existing]);
            var releaseWait = Stopwatch.StartNew();
            while (_portsInUse([AppEnvironment.FrontendPort]) && releaseWait.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(_pollInterval, cancellationToken);
            }
        }

        if (_portsInUse([AppEnvironment.FrontendPort]))
        {
            throw new CliException(BuildPortConflictMessage([AppEnvironment.FrontendPort]));
        }

        Directory.CreateDirectory(_logsDirectory);
        var logPath = LogPathFor("frontend");
        var pid = StartDetachedProcess(spec, logPath);
        var record = new ServiceRecord("frontend", pid, spec.Url, spec.HealthUrl, logPath);
        try
        {
            await WaitForHttpReadyAsync(record, TimeSpan.FromSeconds(waitTimeoutSeconds), cancellationToken);
        }
        catch
        {
            StopRecords([record]);
            throw;
        }

        var updated = state.Services.Where(s => s.Name != "frontend").Append(record).ToArray();
        WriteState(state with { Services = updated, FrontendPath = spec.WorkingDirectory });

        var elapsedSeconds = Program.Seconds(timer);
        output.Result(
            new { ok = true, url = spec.Url, pid, node = spec.Command[0], frontendPath = spec.WorkingDirectory, logPath, elapsedSeconds },
            $"Frontend ready at {spec.Url} (pid {pid}, node={spec.Command[0]}) in {elapsedSeconds}s.");
        return 0;
    }

    internal static RestartPlan PlanRestart(
        StackState state,
        CliOptions options,
        string toolingRoot,
        Func<int, bool>? isAlive = null,
        Func<string, string?>? readNodeVersion = null)
    {
        var aliveCheck = isAlive ?? IsProcessAlive;
        var mergedOverrides = options.Has("--clear-overrides")
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(state.EnvOverrides ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var (key, value) in CliOptions.ParseEnvironmentOverrides(options))
        {
            mergedOverrides[key] = value;
        }

        var includeAudit = state.PublishAuditLogs || state.Services.Any(s => s.Name == "audit-inbox");
        var workerQueue = options.Value("--worker-queue") is { Length: > 0 } explicitQueue
            ? explicitQueue
            : state.Services.FirstOrDefault(s => s.Name == "worker-app")?.QueueId;
        var includeBr = state.Services.Any(s => s.Name == "billing-rules-worker");

        var existingFrontend = state.Services.FirstOrDefault(s => s.Name == "frontend");
        var keepFrontend = false;
        string? frontendPathToStart = null;
        var finalFrontendPath = state.FrontendPath;

        if (options.Has("--no-frontend"))
        {
            finalFrontendPath = null;
        }
        else if (options.Value("--frontend") is { Length: > 0 } explicitFront)
        {
            frontendPathToStart = Path.GetFullPath(explicitFront);
            finalFrontendPath = frontendPathToStart;
        }
        else if (existingFrontend is not null && aliveCheck(existingFrontend.Pid))
        {
            // Frontend proxies HTTP calls to API dynamically; keep ng serve alive across backend flag flips.
            keepFrontend = true;
        }
        else if (!string.IsNullOrWhiteSpace(state.FrontendPath))
        {
            frontendPathToStart = Path.GetFullPath(state.FrontendPath);
            finalFrontendPath = frontendPathToStart;
        }

        var specs = new List<ServiceSpec>();
        if (includeAudit)
        {
            specs.Add(new ServiceSpec(
                "audit-inbox",
                ["dotnet", AuditInboxDll(toolingRoot)],
                Path.Combine(toolingRoot, "development", "audit-inbox"),
                AppEnvironment.BuildAuditInboxEnvironment(state.Backend, state.Db),
                AppEnvironment.AuditInboxPort,
                AuditInboxUrl,
                $"{AuditInboxUrl}/health"));
        }

        var apiDir = Path.Combine(state.Backend, "src", "WebApi");
        specs.Add(new ServiceSpec(
            "api",
            ["dotnet", ApiDll(state.Backend)],
            apiDir,
            AppEnvironment.BuildAppEnvironment("api", state.Backend, apiDir, state.Db, AppEnvironment.ApiPort, includeAudit, overrides: mergedOverrides),
            AppEnvironment.ApiPort,
            ApiUrl,
            $"{ApiUrl}/_health/ready"));

        if (workerQueue is not null)
        {
            AppEnvironment.RequireValidWorkerQueue(state.Backend, state.Db, workerQueue);
            var workerDir = Path.Combine(state.Backend, "src", "WorkerApp");
            specs.Add(new ServiceSpec(
                "worker-app",
                ["dotnet", WorkerDll(state.Backend)],
                workerDir,
                AppEnvironment.BuildAppEnvironment("worker-app", state.Backend, workerDir, state.Db, port: null, includeAudit, workerQueue, mergedOverrides),
                Port: null,
                Url: null,
                HealthUrl: null,
                QueueId: workerQueue));
        }

        if (includeBr)
        {
            var brDir = Path.Combine(state.Backend, "src", "BillingRules", "BillingRules.WorkerApp");
            specs.Add(new ServiceSpec(
                "billing-rules-worker",
                ["dotnet", BillingRulesDll(state.Backend)],
                brDir,
                AppEnvironment.BuildAppEnvironment("billing-rules-worker", state.Backend, brDir, state.Db, AppEnvironment.BillingRulesPort, includeAudit, overrides: mergedOverrides),
                AppEnvironment.BillingRulesPort,
                BillingRulesUrl,
                $"{BillingRulesUrl}/_health/ready"));
        }

        if (frontendPathToStart is not null)
        {
            specs.Add(PlanFrontendSpec(frontendPathToStart, readNodeVersion: readNodeVersion));
        }

        var kept = keepFrontend && existingFrontend is not null ? new[] { existingFrontend } : [];
        var toStop = keepFrontend && existingFrontend is not null
            ? state.Services.Where(s => s.Name != "frontend").ToArray()
            : state.Services;

        return new RestartPlan([.. specs], toStop, kept, mergedOverrides, includeAudit, finalFrontendPath);
    }

    public async Task<int> RestartAsync(CliOptions options, string toolingRoot, Func<string, DotnetProjects> createProjects,
        CancellationToken cancellationToken)
    {
        using var stackLock = Lock();
        var totalTimer = Stopwatch.StartNew();
        var state = ReadState() ?? throw new CliException("No local stack is running. Start one first with e2 up --detach.");
        var plan = PlanRestart(state, options, toolingRoot);
        AppEnvironment.ValidateFeatureOverrides(state.Backend, plan.EnvOverrides, output);

        var buildRequested = options.Has("--build");
        if (!buildRequested)
        {
            foreach (var spec in plan.SpecsToStart.Where(s => s.Command[0] == "dotnet"))
            {
                var dll = spec.Command[1];
                if (!File.Exists(dll))
                {
                    throw new CliException($"Missing built assembly '{dll}'. Re-run with --build.");
                }
            }
        }

        var stopPorts = plan.ServicesToStop
            .Where(s => s.Url is not null)
            .Select(s => new Uri(s.Url!).Port)
            .Distinct()
            .ToArray();
        StopRecords(plan.ServicesToStop);

        var releaseWait = Stopwatch.StartNew();
        while (stopPorts.Length > 0 && _portsInUse(stopPorts) && releaseWait.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(_pollInterval, cancellationToken);
        }

        var startPorts = plan.SpecsToStart.Where(s => s.Port is int).Select(s => s.Port!.Value).ToArray();
        if (startPorts.Length > 0 && _portsInUse(startPorts))
        {
            throw new CliException(BuildPortConflictMessage(startPorts));
        }

        var buildSeconds = 0.0;
        if (buildRequested)
        {
            var buildTimer = Stopwatch.StartNew();
            var buildArgs = options.Has("--with-migrations") ? new[] { "up", "--with-migrations" } : new[] { "up" };
            var projects = createProjects(state.Backend);
            await projects.PreBuildForUpAsync(CliOptions.Parse(buildArgs), plan.SpecsToStart.Select(s => s.Name).ToArray());
            buildSeconds = Program.Seconds(buildTimer);
        }

        Directory.CreateDirectory(_logsDirectory);
        var readyTimer = Stopwatch.StartNew();
        var started = new List<ServiceRecord>();
        var storedOverrides = plan.EnvOverrides.Count > 0 ? plan.EnvOverrides : null;
        try
        {
            foreach (var spec in plan.SpecsToStart)
            {
                var logPath = LogPathFor(spec.Name);
                var pid = StartDetachedProcess(spec, logPath);
                started.Add(new ServiceRecord(spec.Name, pid, spec.Url, spec.HealthUrl, logPath, spec.QueueId));
            }

            var allServices = started.Concat(plan.KeptServices).ToArray();
            WriteState(new StackState(state.Backend, state.Db, DateTimeOffset.UtcNow, allServices,
                plan.PublishAuditLogs, storedOverrides, plan.FrontendPath));

            foreach (var record in started)
            {
                var timeoutSeconds = record.Name == "frontend" && !options.Has("--wait-timeout")
                    ? Math.Max(options.WaitTimeoutSeconds, AppEnvironment.FrontendWaitTimeoutSeconds)
                    : options.WaitTimeoutSeconds;
                if (record.HealthUrl is not null)
                {
                    await WaitForHttpReadyAsync(record, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
                }
                else
                {
                    await WaitForAliveAsync(record, TimeSpan.FromMilliseconds(1500), cancellationToken);
                }
            }
        }
        catch
        {
            StopRecords(started);
            if (plan.KeptServices.Length > 0)
            {
                WriteState(state with { Services = plan.KeptServices });
            }
            else
            {
                File.Delete(_statePath);
            }
            throw;
        }

        var readySeconds = Program.Seconds(readyTimer);
        var totalSeconds = Program.Seconds(totalTimer);
        var combined = started.Concat(plan.KeptServices).ToArray();
        var api = combined.First(s => s.Name == "api");
        var worker = combined.FirstOrDefault(s => s.Name == "worker-app");
        var audit = combined.FirstOrDefault(s => s.Name == "audit-inbox");
        var frontend = combined.FirstOrDefault(s => s.Name == "frontend");
        var keptNames = plan.KeptServices.Select(s => s.Name).ToArray();
        var summary = $"Restarted {started.Count} service(s) in {totalSeconds}s (db={state.Db}" +
            (worker is not null ? $", worker={worker.QueueId}" : "") +
            (keptNames.Length > 0 ? $", kept={string.Join(",", keptNames)}" : "") +
            (storedOverrides is not null ? $", overrides={storedOverrides.Count}" : "") +
            ").";
        output.Result(new
        {
            ok = true,
            restarted = true,
            url = api.Url,
            swaggerUrl = $"{api.Url}/v1/swagger/specification.json",
            auditUrl = audit?.Url,
            frontendUrl = frontend?.Url,
            db = state.Db,
            backend = state.Backend,
            workerQueue = worker?.QueueId,
            keptServices = keptNames,
            readySeconds,
            totalSeconds,
            buildSeconds,
            envOverrides = storedOverrides,
            services = combined.Select(s => new { s.Name, s.Pid, s.Url, s.QueueId, s.LogPath })
        }, summary);
        return 0;
    }

    public int ConsoleLogs(string service, int limit, string? grep, bool json)
    {
        if (!Directory.Exists(_logsDirectory))
        {
            throw new CliException($"No console log files found in '{_logsDirectory}'. Start the stack with e2 up first.");
        }

        var files = string.Equals(service, "all", StringComparison.OrdinalIgnoreCase)
            ? Directory.EnumerateFiles(_logsDirectory, "*.log").Order(StringComparer.Ordinal).ToArray()
            : [LogPathFor(service)];

        var existing = files.Where(File.Exists).ToArray();
        if (existing.Length == 0)
        {
            throw new CliException($"No console log file found for '{service}'.");
        }

        var entries = new List<object>();
        var textLines = new List<string>();
        foreach (var file in existing)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var lines = ReadServiceLogLines(file);
            if (!string.IsNullOrWhiteSpace(grep))
            {
                lines = lines.Where(l => l.Contains(grep, StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            foreach (var line in lines.TakeLast(limit))
            {
                entries.Add(new { service = name, line });
                textLines.Add(existing.Length > 1 ? $"[{name}] {line}" : line);
            }
        }

        output.Result(new { ok = true, source = "console", service, count = entries.Count, entries },
            textLines.Count == 0 ? "No matching console logs." : string.Join(Environment.NewLine, textLines));
        return 0;
    }

    internal static StackState? TryReadRunningState(string stateDirectory)
    {
        var state = ReadState(Path.Combine(stateDirectory, "stack.json"));
        return state is not null && state.Services.Any(s => IsProcessAlive(s.Pid)) ? state : null;
    }

    private void EnsureNotRunning(int[] ports)
    {
        var previous = ReadState();
        var live = previous?.Services.Where(s => IsProcessAlive(s.Pid)).ToArray() ?? [];
        if (live.Length > 0)
        {
            var servicesSummary = string.Join(", ", live.Select(s => $"{s.Name}:{s.Pid}"));
            throw new CliException($"A local stack is already running (db={previous!.Db}, services: {servicesSummary}). Run e2 restart to apply new flags/builds, e2 down first, or reuse the running stack.");
        }
        if (_portsInUse(ports))
        {
            throw new CliException(BuildPortConflictMessage(ports));
        }
    }

    private string BuildPortConflictMessage(int[] ports)
    {
        var listeners = _portListeners(ports);
        if (listeners.Length > 0)
        {
            var details = string.Join(", ", listeners.Select(FormatListener));
            return $"Port(s) in use by another process: {details}. Stop those processes first (e2 down only stops stacks started by e2).";
        }
        return $"Ports ({string.Join(", ", ports)}) are in use without a recorded stack. Stop the running process first (e2 down only stops stacks started by e2).";
    }

    private static string FormatListener(PortListener listener) =>
        $"{listener.Port} (pid {listener.Pid}, {listener.Command})";

    internal static PortListener[] ProbePortListeners(int[] ports)
    {
        if (ports.Length == 0)
        {
            return [];
        }

        if (OperatingSystem.IsWindows())
        {
            var netstat = RunPortProbe("netstat", ["-ano"]);
            return netstat is null ? [] : ParseNetstatOutput(netstat, ports, WindowsProcessName);
        }

        var lsof = RunPortProbe("lsof", ["-nP", $"-iTCP:{string.Join(",", ports.Distinct())}", "-sTCP:LISTEN", "-F", "pcn"]);
        return lsof is null ? [] : ParseLsofFieldOutput(lsof);
    }

    private static string? RunPortProbe(string fileName, string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }
            var stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore timeout cleanup errors.
                }
                return null;
            }
            return stdout;
        }
        catch
        {
            return null;
        }
    }

    private static string WindowsProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch
        {
            return "unknown";
        }
    }

    // Parses `netstat -ano`. A listening TCP socket has a wildcard remote address (0.0.0.0:0 or [::]:0);
    // matching on that instead of the State column keeps this working on non-English Windows.
    internal static PortListener[] ParseNetstatOutput(string output, int[] ports, Func<int, string> processName)
    {
        var results = new List<PortListener>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase) ||
                parts[2] is not ("0.0.0.0:0" or "[::]:0"))
            {
                continue;
            }
            var colon = parts[1].LastIndexOf(':');
            if (colon < 0 || !int.TryParse(parts[1].AsSpan(colon + 1), out var port) || !ports.Contains(port) ||
                !int.TryParse(parts[^1], out var pid) || pid <= 0)
            {
                continue;
            }
            if (!results.Any(existing => existing.Port == port && existing.Pid == pid))
            {
                results.Add(new PortListener(port, pid, processName(pid)));
            }
        }
        return [.. results.OrderBy(r => r.Port).ThenBy(r => r.Pid)];
    }

    internal static PortListener[] ParseLsofFieldOutput(string output)
    {
        var results = new List<PortListener>();
        int currentPid = 0;
        string currentCommand = "";
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length < 2)
            {
                continue;
            }
            switch (line[0])
            {
                case 'p':
                    int.TryParse(line.AsSpan(1), out currentPid);
                    currentCommand = "";
                    break;
                case 'c':
                    currentCommand = line[1..];
                    break;
                case 'n':
                    var colon = line.LastIndexOf(':');
                    if (currentPid > 0 && colon > 0 && int.TryParse(line.AsSpan(colon + 1), out var port))
                    {
                        var cmd = string.IsNullOrWhiteSpace(currentCommand) ? "unknown" : currentCommand;
                        if (!results.Any(existing => existing.Port == port && existing.Pid == currentPid))
                        {
                            results.Add(new PortListener(port, currentPid, cmd));
                        }
                    }
                    break;
            }
        }
        return [.. results.OrderBy(r => r.Port).ThenBy(r => r.Pid)];
    }

    private string LogPathFor(string serviceName) => Path.Combine(_logsDirectory, $"{serviceName}.log");

    internal static int StartDetachedProcess(ServiceSpec spec, string logPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        if (OperatingSystem.IsWindows())
        {
            return StartDetachedWindows(spec, logPath);
        }

        var startInfo = BuildUnixDetachedStartInfo(spec, logPath);
        using var process = Process.Start(startInfo)
            ?? throw new CliException($"Failed to launch '{spec.Name}'.");
        return process.Id;
    }

    internal static ProcessStartInfo BuildUnixDetachedStartInfo(ServiceSpec spec, string logPath, Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        ProcessStartInfo startInfo;
        if (exists("/usr/bin/setsid"))
        {
            // Linux: setsid creates a new session and execs in-place (keeping the exact child PID)
            // so caller process-group teardown cannot kill detached services.
            startInfo = new ProcessStartInfo("/usr/bin/setsid");
            startInfo.ArgumentList.Add("/bin/sh");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("trap '' HUP; exec \"$@\" > \"$E2_LOG_FILE\" 2>&1 < /dev/null");
            startInfo.ArgumentList.Add("_");
        }
        else if (exists("/usr/bin/perl"))
        {
            // macOS (no setsid binary by default): POSIX::setsid() detaches from the caller's process
            // group and redirects fd 0/1/2 before exec'ing the target in-place with the same PID.
            startInfo = new ProcessStartInfo("/usr/bin/perl");
            startInfo.ArgumentList.Add("-MPOSIX");
            startInfo.ArgumentList.Add("-e");
            startInfo.ArgumentList.Add(
                "POSIX::setsid(); $SIG{HUP} = 'IGNORE'; " +
                "open(STDIN, '<', '/dev/null'); " +
                "open(STDOUT, '>', $ENV{E2_LOG_FILE}) or die $!; " +
                "open(STDERR, '>&STDOUT') or die $!; " +
                "exec { $ARGV[0] } @ARGV or die $!;");
            startInfo.ArgumentList.Add("--");
        }
        else
        {
            startInfo = new ProcessStartInfo("/bin/sh");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("trap '' HUP; exec \"$@\" > \"$E2_LOG_FILE\" 2>&1 < /dev/null");
            startInfo.ArgumentList.Add("_");
        }

        startInfo.WorkingDirectory = spec.WorkingDirectory;
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = false;
        startInfo.RedirectStandardOutput = false;
        startInfo.RedirectStandardError = false;
        foreach (var arg in spec.Command)
        {
            startInfo.ArgumentList.Add(arg);
        }
        AppEnvironment.Apply(startInfo, spec.Environment);
        startInfo.Environment["E2_LOG_FILE"] = logPath;
        return startInfo;
    }

    private static int StartDetachedWindows(ServiceSpec spec, string logPath)
    {
        var startInfo = new ProcessStartInfo("powershell")
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(BuildWindowsDetachedScript(spec, logPath));
        AppEnvironment.Apply(startInfo, spec.Environment);

        using var launcher = Process.Start(startInfo) ?? throw new CliException($"Failed to launch '{spec.Name}'.");
        var stdout = launcher.StandardOutput.ReadToEnd().Trim();
        var stderr = launcher.StandardError.ReadToEnd().Trim();
        launcher.WaitForExit(15000);
        if (!int.TryParse(stdout, out var pid) || pid <= 0)
        {
            throw new CliException($"Failed to launch '{spec.Name}': {stderr}");
        }
        return pid;
    }

    // Start-Process must not get -RedirectStandardOutput/-RedirectStandardError: with them PowerShell
    // calls CreateProcess with inherited handles, the service holds the launcher's stdout pipe open, and
    // ReadToEnd() above blocks until the service exits. Without them it uses ShellExecute and the
    // service inherits nothing, so cmd.exe does the log redirection instead. The recorded PID is
    // cmd's; StopProcess kills the whole tree.
    internal static string BuildWindowsDetachedScript(ServiceSpec spec, string logPath)
    {
        static string PsSingleQuote(string value) => "'" + value.Replace("'", "''") + "'";

        var commandLine = string.Join(" ", spec.Command.Select(QuoteForCmd));
        // /s makes cmd strip only the outer quotes and run the rest verbatim, so quoted paths survive.
        var cmdArguments = $"/d /s /c \"{commandLine} > {QuoteForCmd(logPath)} 2>&1\"";
        return $"$p = Start-Process -FilePath 'cmd.exe' -ArgumentList {PsSingleQuote(cmdArguments)} " +
            $"-WorkingDirectory {PsSingleQuote(spec.WorkingDirectory)} " +
            "-WindowStyle Hidden -PassThru; Write-Output $p.Id";
    }

    // Quotes one argument for a cmd.exe command line using the MSVC argv rules the target program
    // parses with. Arguments with cmd metacharacters or delimiters (, ; =) are quoted too, so cmd treats
    // them as literal. cmd still expands %VAR% inside quotes when VAR is defined; no service argument uses '%'.
    internal static string QuoteForCmd(string value)
    {
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || "\"&|<>^(),;=".Contains(c)))
        {
            return value;
        }

        var quoted = new System.Text.StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            quoted.Append(c);
            backslashes = 0;
        }
        quoted.Append('\\', backslashes * 2);
        quoted.Append('"');
        return quoted.ToString();
    }

    private static Process StartForegroundProcess(ServiceSpec spec, Action<string> onLine)
    {
        var startInfo = new ProcessStartInfo(spec.Command[0])
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in spec.Command.Skip(1))
        {
            startInfo.ArgumentList.Add(arg);
        }
        AppEnvironment.Apply(startInfo, spec.Environment);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        if (!process.Start())
        {
            throw new CliException($"Failed to launch '{spec.Name}'.");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task WaitForHttpReadyAsync(ServiceRecord record, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var http = CreateHealthClient(TimeSpan.FromSeconds(2));
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsProcessAlive(record.Pid))
            {
                throw new CliException($"Service '{record.Name}' exited before becoming healthy.{ReadLogTail(record.LogPath)}");
            }
            if (await IsHealthyAsync(http, record.HealthUrl!))
            {
                return;
            }
            await Task.Delay(_pollInterval, cancellationToken);
        }
        throw new CliException($"Service '{record.Name}' did not become healthy at {record.HealthUrl} within {(int)timeout.TotalSeconds}s.{ReadLogTail(record.LogPath)}");
    }

    private static async Task WaitForAliveAsync(ServiceRecord record, TimeSpan settle, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < settle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsProcessAlive(record.Pid))
            {
                throw new CliException($"Service '{record.Name}' exited during startup.{ReadLogTail(record.LogPath)}");
            }
            await Task.Delay(_pollInterval, cancellationToken);
        }
    }

    internal static string ReadLogTail(string logPath)
    {
        var lines = ReadServiceLogLines(logPath);
        if (lines.Length == 0)
        {
            return "";
        }
        var tail = string.Join(Environment.NewLine, lines.TakeLast(40)).Trim();
        return tail.Length == 0 ? "" : $"{Environment.NewLine}Last logs ({logPath}):{Environment.NewLine}{Program.Tail(tail, 3000)}";
    }

    internal static string[] ReadServiceLogLines(string logPath)
    {
        var combined = new List<string>();
        if (File.Exists(logPath))
        {
            combined.AddRange(ReadAllLinesShared(logPath));
        }
        var errPath = logPath + ".err";
        if (File.Exists(errPath))
        {
            combined.AddRange(ReadAllLinesShared(errPath));
        }
        return [.. combined];
    }

    private static string[] ReadAllLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }
        return [.. lines];
    }

    private static HttpClient CreateHealthClient(TimeSpan timeout) =>
        new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = timeout };

    private static async Task<bool> IsHealthyAsync(HttpClient http, string url)
    {
        try
        {
            using var response = await http.GetAsync(url);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static void StopRecords(IEnumerable<ServiceRecord> records)
    {
        foreach (var record in records)
        {
            using var process = GetRunningProcess(record.Pid);
            if (process is not null)
            {
                StopProcess(process);
            }
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            if (!OperatingSystem.IsWindows())
            {
                // Give ASP.NET Core / WorkerApp a brief chance to flush Serilog/OTLP before force-killing.
                try
                {
                    using var term = Process.Start(new ProcessStartInfo("/bin/kill", ["-TERM", process.Id.ToString()])
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    term?.WaitForExit(1000);
                }
                catch
                {
                    // Fall through to Kill.
                }
                if (process.WaitForExit(3000))
                {
                    return;
                }
            }
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already exited.
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        using var process = GetRunningProcess(pid);
        return process is not null;
    }

    private static Process? GetRunningProcess(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                return process;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Not running.
        }
        process?.Dispose();
        return null;
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(stateDirectory);
        try
        {
            return File.Open(Path.Combine(stateDirectory, "stack.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new CliException("Another e2 up, down, or worker command is using the stack state. Wait for it to finish.");
        }
    }

    private void WriteState(StackState state)
    {
        Directory.CreateDirectory(stateDirectory);
        var staging = _statePath + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(state, _jsonOptions));
        File.Move(staging, _statePath, overwrite: true);
    }

    private StackState? ReadState() => ReadState(_statePath);

    private static StackState? ReadState(string statePath) =>
        File.Exists(statePath) ? JsonSerializer.Deserialize<StackState>(File.ReadAllText(statePath), _jsonOptions) : null;

    internal static bool PortsInUse(params int[] ports)
    {
        try
        {
            var active = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            if (active.Any(endpoint => ports.Contains(endpoint.Port)))
            {
                return true;
            }
        }
        catch (NetworkInformationException)
        {
            // Fall through to direct loopback probe.
        }

        foreach (var port in ports)
        {
            if (CanConnectLoopback(IPAddress.Loopback, port) || CanConnectLoopback(IPAddress.IPv6Loopback, port))
            {
                return true;
            }
        }
        return false;
    }

    private static bool CanConnectLoopback(IPAddress address, int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient(address.AddressFamily);
            var task = client.ConnectAsync(address, port);
            return task.Wait(TimeSpan.FromMilliseconds(150)) && client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
