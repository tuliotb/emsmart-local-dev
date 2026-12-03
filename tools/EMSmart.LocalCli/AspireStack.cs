using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal sealed record StackState(int Pid, string Backend, string Db, string Profile, int Port, int DashboardPort,
    string LogPath, DateTimeOffset StartedAt);

internal sealed class AspireStack(string stateDirectory, ProcessRunner processes, ConsoleOutput output, Func<bool>? portsInUse = null)
{
    internal const string LogRelayCommand = "__aspire-log-relay";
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
        var aspire = Path.Combine(toolingRoot, "development", "aspire-prototype");
        await Program.RestoreAspireToolsAsync(processes, aspire);
        var logPath = Path.Combine(stateDirectory, "aspire.log");
        var profile = options.Has("--only") ? "api" : "full";
        var workerQueue = options.Value("--worker-queue") is { Length: > 0 } explicitQueue
            ? explicitQueue
            : Environment.GetEnvironmentVariable("Emsmart__WorkerQueueId") is { Length: > 0 } envQueue
                ? envQueue
                : null;
        var args = Program.UpArguments(options, backend).ToList();
        if ((options.ExplicitDb ?? options.ConfiguredDb) is null)
        {
            args.Add($"--Emsmart:Database={options.Database}");
        }
        if (!options.Has("--only"))
        {
            args.Add("--Emsmart:Profile=full");
        }

        output.Info($"Starting Aspire. Logs are in {logPath}");
        var timer = Stopwatch.StartNew();
        using var relay = StartRelay(Path.Combine(aspire, "AppHost"),
            [_statePath, logPath, backend, options.Database, profile, Program.SkipMigrations(options), .. args]);
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(1)
            };
            using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readyTimeout.CancelAfter(TimeSpan.FromSeconds(options.WaitTimeoutSeconds));
            var relayExited = relay.WaitForExitAsync(readyTimeout.Token);
            var apiReady = false;
            while (!readyTimeout.IsCancellationRequested)
            {
                if (relay.HasExited)
                {
                    throw new CliException($"Aspire exited before the API became ready (exit {relay.ExitCode}).{LogTail(logPath)}");
                }
                if (FindFailedResource(logPath, workerQueue is not null) is { } failedResource)
                {
                    // Allow ResourceLifecycleLogger to flush trailing child log lines to aspire.log.
                    await Task.Delay(TimeSpan.FromMilliseconds(350), readyTimeout.Token);
                    throw new CliException($"Resource '{failedResource}' failed to start.{LogTail(logPath)}");
                }
                var state = ReadState();
                using var appHost = GetRunningProcess(state);
                if (appHost is not null)
                {
                    if (!apiReady)
                    {
                        try
                        {
                            using var response = await http.GetAsync(ApiUrl + "/_health/ready", readyTimeout.Token);
                            if (response.StatusCode == HttpStatusCode.OK && !appHost.HasExited)
                            {
                                apiReady = true;
                            }
                        }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                        {
                            // Retry while the API is starting or the health endpoint is still waiting on dependencies.
                        }
                    }

                    if (apiReady && !appHost.HasExited && (workerQueue is null || HasResourceState(logPath, "worker-app", "Running")))
                    {
                        var readySeconds = Program.Seconds(timer);
                        if (workerQueue is not null)
                        {
                            output.Result(new { ok = true, url = ApiUrl, dashboardUrl = DashboardUrl, state!.Pid,
                                profile, db = state.Db, workerQueue, readySeconds, logPath },
                                $"API ready at {ApiUrl} and worker-app running ({workerQueue}) in {readySeconds}s. Aspire PID {state.Pid}. Dashboard {DashboardUrl}. Logs {logPath}");
                        }
                        else
                        {
                            output.Result(new { ok = true, url = ApiUrl, dashboardUrl = DashboardUrl, state!.Pid,
                                profile, db = state.Db, readySeconds, logPath },
                                $"API ready at {ApiUrl} in {readySeconds}s. Aspire PID {state.Pid}. Dashboard {DashboardUrl}. Logs {logPath}");
                        }
                        return 0;
                    }
                }
                await Task.WhenAny(Task.Delay(_pollInterval, readyTimeout.Token), relayExited);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var waitingOn = apiReady && workerQueue is not null ? $"worker-app ({workerQueue})" : "The API";
            throw new CliException($"{waitingOn} did not become ready within {options.WaitTimeoutSeconds}s.{LogTail(logPath)}");
        }
        catch
        {
            var state = ReadState();
            using var appHost = GetRunningProcess(state);
            if (appHost is not null)
            {
                if (await StopAsync(appHost, state?.Backend))
                {
                    File.Delete(_statePath);
                }
            }
            else
            {
                ForceStop(relay);
                File.Delete(_statePath);
            }
            throw;
        }
    }

    public async Task<int> DownAsync()
    {
        using var stackLock = Lock();
        var state = ReadState();
        using var appHost = GetRunningProcess(state);
        if (appHost is null)
        {
            return AlreadyStopped();
        }

        if (!await IsAppHostLauncherAsync(appHost, state!))
        {
            if (appHost.HasExited)
            {
                return AlreadyStopped();
            }
            throw new CliException($"PID {appHost.Id} does not match the recorded Aspire launcher. Stop the stack through its original launcher.");
        }

        var timer = Stopwatch.StartNew();
        if (!await StopAsync(appHost, state!.Backend))
        {
            throw new CliException($"Aspire PID {appHost.Id} or its ports are still active. See {state!.LogPath}.");
        }
        File.Delete(_statePath);
        var elapsedSeconds = Program.Seconds(timer);
        output.Result(new { ok = true, stoppedPid = appHost.Id, elapsedSeconds, portsFree = true },
            $"Stopped Aspire PID {appHost.Id} in {elapsedSeconds}s. Ports 5001, 5088, and 15173 are free.");
        return 0;
    }

    private int AlreadyStopped()
    {
        if (_portsInUse())
        {
            throw new CliException($"One of these ports is in use without a live detached Aspire process: {PortList}. Stop the running stack through its original launcher.");
        }
        File.Delete(_statePath);
        output.Result(new { ok = true, alreadyStopped = true }, "Aspire is already stopped.");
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
            if (!process.HasExited && (process.StartTime.ToUniversalTime() - state.StartedAt.UtcDateTime).Duration() <= TimeSpan.FromSeconds(1))
            {
                return process;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The process may exit while its start time is being read.
        }
        process?.Dispose();
        return null;
    }

    private async Task<bool> IsAppHostLauncherAsync(Process process, StackState state)
    {
        var pid = process.Id.ToString(CultureInfo.InvariantCulture);
        string[] command = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-Command", $"(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').CommandLine"]
            : ["ps", "-ww", "-p", pid, "-o", "command="];
        var result = await processes.RunAsync(command, timeoutSeconds: 10);
        return result.Ok && !process.HasExited && IsAppHostCommand(process.ProcessName, result.Stdout, state);
    }

    internal static bool IsAppHostCommand(string processName, string command, StackState state) =>
        processName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
        command.Contains("run --project . --", StringComparison.Ordinal) &&
        HasArgument(command, $"--Emsmart:Backend={state.Backend}") &&
        HasArgument(command, $"--Emsmart:Database={state.Db}") &&
        HasArgument(command, $"--Emsmart:Profile={state.Profile}");

    private static bool HasArgument(string command, string argument) =>
        Regex.IsMatch(command, $@"(?:^|[\s""]){Regex.Escape(argument)}(?:[\s""]|$)");

    private async Task<bool> StopAsync(Process launcher, string? backend)
    {
        if (OperatingSystem.IsWindows())
        {
            ForceStop(launcher);
            return await WaitStoppedAsync(launcher, TimeSpan.FromSeconds(20), backend: backend);
        }

        var runner = new ProcessRunner(CancellationToken.None);
        using var appHost = await FindAppHostChildAsync(runner, launcher);
        var target = appHost ?? launcher;
        if (!target.HasExited)
        {
            await runner.RunAsync(["kill", "-TERM", target.Id.ToString(CultureInfo.InvariantCulture)],
                timeoutSeconds: 2);
        }
        if (await WaitStoppedAsync(launcher, TimeSpan.FromSeconds(20), appHost, backend))
        {
            return true;
        }

        if (appHost is not null)
        {
            ForceStop(appHost);
        }
        ForceStop(launcher);
        return await WaitStoppedAsync(launcher, TimeSpan.FromSeconds(5), appHost, backend);
    }

    private static async Task<Process?> FindAppHostChildAsync(ProcessRunner runner, Process launcher)
    {
        var result = await runner.RunAsync(["ps", "-ww", "-axo", "pid=,ppid=,command="], timeoutSeconds: 5);
        foreach (var line in result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Trim().Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 3 && int.TryParse(fields[0], out var pid) &&
                int.TryParse(fields[1], out var parent) && parent == launcher.Id &&
                Regex.IsMatch(fields[2], @"(?:^|/)AspirePrototype\.AppHost(?:\.dll)?(?:\s|$)"))
            {
                try
                {
                    return Process.GetProcessById(pid);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }
        return null;
    }

    private async Task<bool> WaitStoppedAsync(Process process, TimeSpan timeout, Process? child = null, string? backend = null)
    {
        var runner = new ProcessRunner(CancellationToken.None);
        var timer = Stopwatch.StartNew();
        do
        {
            if (process.HasExited && (child is null || child.HasExited) && !_portsInUse() &&
                !await HasBackendProcessesAsync(runner, backend))
            {
                return true;
            }
            await Task.Delay(_pollInterval);
        } while (timer.Elapsed < timeout);
        return process.HasExited && (child is null || child.HasExited) && !_portsInUse() &&
            !await HasBackendProcessesAsync(runner, backend);
    }

    private static async Task<bool> HasBackendProcessesAsync(ProcessRunner runner, string? backend)
    {
        if (string.IsNullOrWhiteSpace(backend))
        {
            return false;
        }

        string[] command = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-Command", "Get-CimInstance Win32_Process | ForEach-Object { \"$($_.ProcessId) $($_.CommandLine)\" }"]
            : ["ps", "-ww", "-axo", "pid=,command="];
        var result = await runner.RunAsync(command, timeoutSeconds: 5);
        return result.Ok && ContainsBackendAppProcess(result.Stdout, backend);
    }

    internal static bool ContainsBackendAppProcess(string processListing, string backend)
    {
        var normalizedBackend = Path.GetFullPath(backend).Replace('\\', '/').TrimEnd('/');
        foreach (var rawLine in processListing.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().Replace('\\', '/');
            if (!line.Contains(normalizedBackend, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (Regex.IsMatch(line, @"EMSmartApi\.WebApi|src/WebApi|WorkerApp\.dll|src/WorkerApp|BillingRules\.WorkerApp",
                RegexOptions.IgnoreCase))
            {
                return true;
            }
        }
        return false;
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

    private static void ForceStop(Process process)
    {
        if (!process.HasExited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited before the signal was sent.
            }
        }
    }

    private static Process StartRelay(string workingDirectory, string[] args)
    {
        // A separate process keeps both log pipes open after the calling e2 command exits.
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "dotnet" : "nohup")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (!OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("dotnet");
        }
        foreach (var arg in new[] { typeof(AspireStack).Assembly.Location, LogRelayCommand }.Concat(args))
        {
            start.ArgumentList.Add(arg);
        }
        try
        {
            var relay = Process.Start(start)!;
            relay.StandardInput.Close();
            return relay;
        }
        catch (Win32Exception ex)
        {
            throw new CliException($"Could not start the Aspire log relay. {ex.Message}");
        }
    }

    [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static extern int CreateSession();

    internal static async Task<int> RunLogRelayAsync(string[] args)
    {
        if (args is not [var statePath, var logPath, var backend, var db, var profile, var skipMigrations, .. var flags])
        {
            return 1;
        }
        await using var stream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var writer = new StreamWriter(stream) { AutoFlush = true };
        var log = TextWriter.Synchronized(writer);
        if (!OperatingSystem.IsWindows() && CreateSession() == -1)
        {
            log.WriteLine($"Could not detach the Aspire log relay. {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            return 1;
        }
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["SkipMigrations"] = skipMigrations;
        foreach (var arg in new[] { "run", "--project", ".", "--" }.Concat(flags))
        {
            start.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += WriteLogLine;
        process.ErrorDataReceived += WriteLogLine;
        var started = false;
        try
        {
            started = process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            // Publish the PID before readiness so a later e2 down can recover an interrupted launch.
            var state = new StackState(process.Id, backend, db, profile, ApiPort, DashboardPort, logPath,
                process.StartTime.ToUniversalTime());
            var staging = statePath + ".tmp";
            File.WriteAllText(staging, JsonSerializer.Serialize(state, _jsonOptions));
            File.Move(staging, statePath, overwrite: true);
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            log.WriteLine(ex.Message);
            if (started)
            {
                ForceStop(process);
            }
            return 1;
        }

        void WriteLogLine(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not null)
            {
                log.WriteLine(e.Data);
            }
        }
    }

    internal static string? FindFailedResource(string logPath, bool watchWorker)
    {
        if (!File.Exists(logPath))
        {
            return null;
        }
        using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            const string prefix = "[e2-resource-failed] ";
            var index = line.IndexOf(prefix, StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }
            var name = line[(index + prefix.Length)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.Equals(name, "api", StringComparison.OrdinalIgnoreCase) ||
                (watchWorker && string.Equals(name, "worker-app", StringComparison.OrdinalIgnoreCase)))
            {
                return name;
            }
        }
        return null;
    }

    internal static bool HasResourceState(string logPath, string resourceName, string expectedState)
    {
        if (!File.Exists(logPath))
        {
            return false;
        }
        var marker = $"[e2-resource-state] {resourceName}={expectedState}";
        using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string LogTail(string logPath)
    {
        if (!File.Exists(logPath))
        {
            return $" See {logPath}.";
        }

        using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var tail = new Queue<string>(40);
        while (reader.ReadLine() is { } line)
        {
            if (tail.Count == 40)
            {
                tail.Dequeue();
            }
            tail.Enqueue(Regex.Replace(line, @"([?&]t=)[^\s&]+", "$1[redacted]"));
        }
        return $" Last lines of {logPath}:{Environment.NewLine}{string.Join(Environment.NewLine, tail)}";
    }
}
