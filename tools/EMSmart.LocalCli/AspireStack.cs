using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal sealed record StackState(int Pid, string Backend, string Db, string Profile, int Port, int DashboardPort,
    string LogPath, DateTimeOffset StartedAt);

internal sealed record AspireStartInfo(int AppHostPid, string DashboardUrl, string LogFile);

internal sealed class AspireStack(string stateDirectory, ProcessRunner processes, ConsoleOutput output, Func<bool>? portsInUse = null)
{
    internal const string AspireCliPackage = "aspire.cli@17.0.1";
    internal const string AppHostRelativePath = "development/aspire-prototype/AppHost/AspirePrototype.AppHost.csproj";
    private const int ApiPort = 5001;
    internal const int AuditInboxPort = 5088;
    private const int DashboardPort = 15173;
    private const string PortList = "5001, 5088, or 15173";
    private const string ApiUrl = "http://127.0.0.1:5001";
    private const string DashboardUrl = "http://localhost:15173";
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(250);
    private readonly string _statePath = Path.Combine(stateDirectory, "stack.json");
    private readonly Func<bool> _portsInUse = portsInUse ?? (() => PortsInUse(ApiPort, AuditInboxPort, DashboardPort));

    internal static string StateDirectory()
    {
        var migrations = Path.TrimEndingDirectorySeparator(MigrationCache.DefaultDirectory());
        return Path.GetDirectoryName(migrations) ?? migrations;
    }

    internal static string AppHostProjectPath(string toolingRoot) =>
        Path.Combine(toolingRoot, AppHostRelativePath);

    internal static string[] CliCommand(params string[] args) =>
        ["dnx", AspireCliPackage, "--yes", "--", .. args];

    internal static string[] StartArguments(string appHostProject, string[] appHostArgs) =>
        CliCommand(["start", "--apphost", appHostProject, "--format", "Json", "--non-interactive", "--", .. appHostArgs]);

    internal static string[] RunArguments(string appHostProject, string[] appHostArgs) =>
        CliCommand(["run", "--apphost", appHostProject, "--", .. appHostArgs]);

    internal static string[] WaitArguments(string resource, string status, int timeoutSeconds) =>
        CliCommand("wait", resource, "--status", status, "--timeout", timeoutSeconds.ToString(CultureInfo.InvariantCulture));

    internal static string[] StopArguments(string appHostProject) =>
        CliCommand("stop", "--apphost", appHostProject);

    internal static string[] DescribeArguments(bool json) =>
        CliCommand("describe", "--format", json ? "Json" : "Table");

    internal static string[] ConsoleLogsArguments(string service, int limit, string? grep, bool json)
    {
        List<string> args = ["logs"];
        if (!string.Equals(service, "all", StringComparison.OrdinalIgnoreCase))
        {
            args.Add(service);
        }
        args.AddRange(["--tail", limit.ToString(CultureInfo.InvariantCulture), "--timestamps"]);
        if (!string.IsNullOrWhiteSpace(grep))
        {
            args.AddRange(["--search", grep]);
        }
        if (json)
        {
            args.AddRange(["--format", "Json"]);
        }
        return CliCommand([.. args]);
    }

    internal static string[] SwitchWorkerQueueArguments(string queueId) =>
        CliCommand("resource", "worker-app", "select-queue", "--queue", queueId, "--non-interactive");

    internal static AspireStartInfo ParseStartOutput(string stdout)
    {
        var json = ExtractJsonObject(stdout);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var pid = root.TryGetProperty("appHostPid", out var pidProp) && pidProp.TryGetInt32(out var parsedPid) ? parsedPid : 0;
        var dashboard = root.TryGetProperty("dashboardUrl", out var dashProp) ? dashProp.GetString() ?? DashboardUrl : DashboardUrl;
        var logFile = root.TryGetProperty("logFile", out var logProp) ? logProp.GetString() ?? "" : "";
        return new AspireStartInfo(pid, RedactToken(dashboard), logFile);
    }

    internal static string ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new CliException($"Unexpected Aspire CLI output (no JSON object found): {Program.Tail(text.Trim(), 1000)}");
        }
        return text[start..(end + 1)];
    }

    internal static string ExtractJsonPayload(string text)
    {
        var objStart = text.IndexOf('{');
        var arrStart = text.IndexOf('[');
        var start = (objStart, arrStart) switch
        {
            (< 0, < 0) => -1,
            (< 0, _) => arrStart,
            (_, < 0) => objStart,
            _ => Math.Min(objStart, arrStart)
        };
        if (start < 0)
        {
            throw new CliException($"Unexpected Aspire CLI output (no JSON payload found): {Program.Tail(text.Trim(), 1000)}");
        }
        var endChar = text[start] == '[' ? ']' : '}';
        var end = text.LastIndexOf(endChar);
        if (end <= start)
        {
            throw new CliException($"Unexpected Aspire CLI output (incomplete JSON payload): {Program.Tail(text.Trim(), 1000)}");
        }
        return text[start..(end + 1)];
    }

    public async Task<int> UpAsync(CliOptions options, string backend, string toolingRoot, CancellationToken cancellationToken)
    {
        using var stackLock = Lock();
        var previous = ReadState();
        using var running = GetRunningProcess(previous);
        if (running is not null || _portsInUse())
        {
            throw new CliException($"An Aspire stack is recorded or one of these ports is in use: {PortList}. Run e2 down for a detached stack, or reuse the running stack.");
        }

        File.Delete(_statePath);
        var aspireDir = Path.Combine(toolingRoot, "development", "aspire-prototype");
        await Program.RestoreAspireToolsAsync(processes, aspireDir);

        var appHostProject = AppHostProjectPath(toolingRoot);
        var profile = options.Has("--only") ? "api" : "full";
        var workerQueue = options.Value("--worker-queue") is { Length: > 0 } explicitQueue
            ? explicitQueue
            : Environment.GetEnvironmentVariable("Emsmart__WorkerQueueId") is { Length: > 0 } envQueue
                ? envQueue
                : null;
        var appHostArgs = Program.UpArguments(options, backend).ToList();
        if ((options.ExplicitDb ?? options.ConfiguredDb) is null)
        {
            appHostArgs.Add($"--Emsmart:Database={options.Database}");
        }
        if (!options.Has("--only"))
        {
            appHostArgs.Add("--Emsmart:Profile=full");
        }

        output.Info("Starting Aspire AppHost in detached mode...");
        var timer = Stopwatch.StartNew();
        var startTimeout = Math.Max(options.WaitTimeoutSeconds, 120);
        var startResult = await processes.RunAsync(
            StartArguments(appHostProject, [.. appHostArgs]),
            toolingRoot,
            start =>
            {
                DotnetProjects.ConfigureDotnet(start);
                start.Environment["SkipMigrations"] = Program.SkipMigrations(options);
                start.Environment["ASPIRE_CLI_START_TIMEOUT"] = startTimeout.ToString(CultureInfo.InvariantCulture);
            },
            timeoutSeconds: startTimeout + 30);

        if (!startResult.Ok)
        {
            throw new CliException($"Aspire failed to start (exit {startResult.ExitCode}):{Environment.NewLine}{Program.Tail(RedactToken(startResult.Output.Trim()), 2500)}");
        }

        var startInfo = ParseStartOutput(startResult.Stdout);
        var state = new StackState(startInfo.AppHostPid, Path.GetFullPath(backend), options.Database, profile,
            ApiPort, DashboardPort, startInfo.LogFile, DateTimeOffset.UtcNow);
        WriteState(state);

        try
        {
            await WaitForResourceAsync("api", "healthy", options.WaitTimeoutSeconds, toolingRoot, cancellationToken);
            if (workerQueue is not null)
            {
                await WaitForResourceAsync("worker-app", "up", options.WaitTimeoutSeconds, toolingRoot, cancellationToken);
            }
        }
        catch
        {
            await StopQuietlyAsync(appHostProject, toolingRoot);
            File.Delete(_statePath);
            throw;
        }

        var readySeconds = Program.Seconds(timer);
        if (workerQueue is not null)
        {
            output.Result(new
            {
                ok = true,
                url = ApiUrl,
                dashboardUrl = DashboardUrl,
                pid = state.Pid,
                profile,
                db = state.Db,
                workerQueue,
                readySeconds,
                logPath = state.LogPath
            }, $"API ready at {ApiUrl} and worker-app running ({workerQueue}) in {readySeconds}s. Aspire PID {state.Pid}. Dashboard {DashboardUrl}.");
        }
        else
        {
            output.Result(new
            {
                ok = true,
                url = ApiUrl,
                dashboardUrl = DashboardUrl,
                pid = state.Pid,
                profile,
                db = state.Db,
                readySeconds,
                logPath = state.LogPath
            }, $"API ready at {ApiUrl} in {readySeconds}s. Aspire PID {state.Pid}. Dashboard {DashboardUrl}.");
        }
        return 0;
    }

    private async Task WaitForResourceAsync(string resource, string status, int timeoutSeconds, string toolingRoot, CancellationToken cancellationToken)
    {
        var waitResult = await processes.RunAsync(
            WaitArguments(resource, status, timeoutSeconds),
            toolingRoot,
            DotnetProjects.ConfigureDotnet,
            timeoutSeconds: timeoutSeconds + 15);
        if (waitResult.Ok)
        {
            return;
        }

        var logs = await ReadResourceLogsTailAsync(resource, toolingRoot);
        var reason = Program.Tail(RedactToken(waitResult.Output.Trim()), 1500);
        throw new CliException($"Resource '{resource}' did not reach '{status}' (exit {waitResult.ExitCode}): {reason}{logs}");
    }

    private async Task<string> ReadResourceLogsTailAsync(string resource, string toolingRoot)
    {
        var runner = new ProcessRunner(CancellationToken.None);
        var result = await runner.RunAsync(
            ConsoleLogsArguments(resource, 40, grep: null, json: false),
            toolingRoot,
            DotnetProjects.ConfigureDotnet,
            timeoutSeconds: 15);
        var text = result.Stdout.Trim();
        return text.Length == 0 ? "" : $"{Environment.NewLine}Last console logs for {resource}:{Environment.NewLine}{Program.Tail(RedactToken(text), 3000)}";
    }

    private async Task StopQuietlyAsync(string appHostProject, string toolingRoot)
    {
        var runner = new ProcessRunner(CancellationToken.None);
        await runner.RunAsync(StopArguments(appHostProject), toolingRoot, DotnetProjects.ConfigureDotnet, timeoutSeconds: 30);
    }

    public async Task<int> DownAsync(string toolingRoot)
    {
        using var stackLock = Lock();
        var state = ReadState();
        var appHostProject = AppHostProjectPath(toolingRoot);
        var timer = Stopwatch.StartNew();
        var result = await processes.RunAsync(StopArguments(appHostProject), toolingRoot, DotnetProjects.ConfigureDotnet, timeoutSeconds: 45);
        File.Delete(_statePath);

        if (!result.Ok)
        {
            throw new CliException($"Aspire stop failed (exit {result.ExitCode}): {Program.Tail(result.Output.Trim(), 1500)}");
        }

        if (result.Output.Contains("No AppHost is currently running", StringComparison.OrdinalIgnoreCase))
        {
            if (_portsInUse())
            {
                throw new CliException($"One of these ports is in use without a running Aspire AppHost: {PortList}. Stop the running process manually.");
            }
            output.Result(new { ok = true, alreadyStopped = true }, "Aspire is already stopped.");
            return 0;
        }

        var wait = Stopwatch.StartNew();
        while (_portsInUse() && wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(_pollInterval);
        }
        var portsFree = !_portsInUse();
        var elapsedSeconds = Program.Seconds(timer);
        output.Result(new { ok = true, stoppedPid = state?.Pid ?? 0, elapsedSeconds, portsFree },
            $"Stopped Aspire in {elapsedSeconds}s. Ports 5001, 5088, and 15173 are {(portsFree ? "free" : "still releasing")}.");
        return 0;
    }

    public async Task<int> StatusAsync(string toolingRoot, bool json)
    {
        var result = await processes.RunAsync(DescribeArguments(json), toolingRoot, DotnetProjects.ConfigureDotnet, timeoutSeconds: 30);
        if (!result.Ok)
        {
            throw new CliException($"Could not inspect Aspire resources: {Program.Tail(RedactToken(result.Output.Trim()), 1500)}");
        }
        if (json)
        {
            using var doc = JsonDocument.Parse(ExtractJsonPayload(result.Stdout));
            var state = ReadState();
            output.Result(new { ok = true, db = state?.Db, backend = state?.Backend, resources = doc.RootElement.Clone() }, "");
        }
        else
        {
            output.Result(new { ok = true }, RedactToken(result.Stdout.TrimEnd()));
        }
        return 0;
    }

    public async Task<int> ConsoleLogsAsync(string toolingRoot, string service, int limit, string? grep, bool json)
    {
        var result = await processes.RunAsync(
            ConsoleLogsArguments(service, limit, grep, json),
            toolingRoot,
            DotnetProjects.ConfigureDotnet,
            timeoutSeconds: 30);
        if (!result.Ok)
        {
            throw new CliException($"Could not read Aspire console logs for '{service}': {Program.Tail(RedactToken(result.Output.Trim()), 1500)}");
        }
        if (json)
        {
            var entries = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.StartsWith('{'))
                .Select(line => JsonDocument.Parse(line).RootElement.Clone())
                .ToArray();
            output.Result(new { ok = true, source = "console", service, count = entries.Length, entries }, "");
        }
        else
        {
            output.Result(new { ok = true }, RedactToken(result.Stdout.TrimEnd()));
        }
        return 0;
    }

    public async Task<int> SwitchWorkerQueueAsync(string toolingRoot, string queueId)
    {
        var timer = Stopwatch.StartNew();
        var result = await processes.RunAsync(
            SwitchWorkerQueueArguments(queueId),
            toolingRoot,
            DotnetProjects.ConfigureDotnet,
            timeoutSeconds: 45);
        if (!result.Ok)
        {
            throw new CliException($"Could not switch worker-app to queue '{queueId}': {Program.Tail(RedactToken(result.Output.Trim()), 1500)}");
        }
        var elapsedSeconds = Program.Seconds(timer);
        output.Result(new { ok = true, workerQueue = queueId, elapsedSeconds },
            $"Switched worker-app to '{queueId}' in {elapsedSeconds}s.");
        return 0;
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
            throw new CliException("Another e2 up or down command is using the Aspire state. Wait for it to finish.");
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

    internal static StackState? TryReadRunningState(string stateDirectory)
    {
        var state = ReadState(Path.Combine(stateDirectory, "stack.json"));
        using var process = GetRunningProcess(state);
        return process is null ? null : state;
    }

    private static StackState? ReadState(string statePath) =>
        File.Exists(statePath) ? JsonSerializer.Deserialize<StackState>(File.ReadAllText(statePath), _jsonOptions) : null;

    private static Process? GetRunningProcess(StackState? state)
    {
        if (state is null || state.Pid <= 0)
        {
            return null;
        }

        Process? process = null;
        try
        {
            process = Process.GetProcessById(state.Pid);
            if (!process.HasExited)
            {
                return process;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The process is no longer running.
        }
        process?.Dispose();
        return null;
    }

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

    private static string RedactToken(string text) =>
        Regex.Replace(text, @"([?&]t=)[^\s&""]+", "$1[redacted]");
}
