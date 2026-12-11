using System.Net;
using System.Net.Sockets;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class LocalStackTests
{
    [Fact]
    public void DetectsAnActualLoopbackListener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.True(LocalStack.PortsInUse(port));
        listener.Stop();
        Assert.False(LocalStack.PortsInUse(port));
    }

    [Fact]
    public void BuildsLocalAppEnvironmentWithLokiAndOtlpAndIsolatedQueues()
    {
        using var backend = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "External": { "BaseUrl": "https://prod.example.com" },
              "AwsCredentialManager": { "secrets": { "db-key": "prod/db-key" } },
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-audit-dev" } },
                { "Id": "billing-rules-v2-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-br-dev" } }
              ] }
            }
            """);
        backend.Write("src/WorkerApp/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "encounter-import-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-import-dev" } }
              ] }
            }
            """);

        var env = AppEnvironment.BuildAppEnvironment(
            "api", backend.Root, Path.Combine(backend.Root, "src", "WebApi"), "am21776-local", AppEnvironment.ApiPort);

        Assert.Equal("http://127.0.0.1:9", env["External__BaseUrl"]);
        Assert.Equal("emsmart-local/db-key", env["AwsCredentialManager__secrets__db-key"]);
        Assert.Equal("http://127.0.0.1:5001", env["ASPNETCORE_URLS"]);
        Assert.Equal("true", env["LocalDevelopment__Enabled"]);
        Assert.Equal("true", env["LocalDevelopment__PublishAuditLogs"]);
        Assert.Equal("am21776-local", env["Serilog__WriteTo__0__Args__labels__1__value"]);
        Assert.Equal("api", env["Serilog__WriteTo__0__Args__labels__0__value"]);
        Assert.Equal(AppEnvironment.OtlpEndpoint, env["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        Assert.Equal(AppEnvironment.OtlpEndpoint, env["OpenTelemetry__Endpoint"]);
        Assert.Contains(Floci.QueuePrefix("am21776-local") + "emsmart2-audit-dev", env["QueueManager__queues__0__Configuration__QueueUrl"]);

        var workerEnv = AppEnvironment.BuildAppEnvironment(
            "worker-app", backend.Root, Path.Combine(backend.Root, "src", "WorkerApp"), "am21776-local",
            port: null, publishAuditLogs: true, workerQueueId: "encounter-import-queue");
        Assert.Equal("encounter-import-queue", workerEnv["QueueMessageTransport__queueId"]);
        Assert.Equal("1", workerEnv["QueueManager__queues__0__Configuration__PoolingMaxTimeout"]);
        Assert.Equal("false", workerEnv["LocalE2E__SeedBillingRulesMetadata"]);
        Assert.Equal("false", env["LocalE2E__SeedBillingRulesMetadata"]);

        var billingRulesEnv = AppEnvironment.BuildAppEnvironment(
            "billing-rules-worker", backend.Root, Path.Combine(backend.Root, "src", "BillingRules", "BillingRules.WorkerApp"),
            "am21776-local", AppEnvironment.BillingRulesPort);
        Assert.Equal("true", billingRulesEnv["LocalE2E__SeedBillingRulesMetadata"]);
    }

    [Fact]
    public void RejectsUnknownWorkerQueueWithHelpfulList()
    {
        using var backend = new TemporaryDirectory();
        backend.Write("src/WorkerApp/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "encounter-import-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-import-dev" } },
                { "Id": "worker-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-worker-dev" } }
              ] }
            }
            """);

        var ex = Assert.Throws<CliException>(() =>
            AppEnvironment.RequireValidWorkerQueue(backend.Root, "lab-local", "no-such-queue"));
        Assert.Contains("encounter-import-queue", ex.Message);
        Assert.Contains("worker-queue", ex.Message);
    }

    [Fact]
    public void RejectsOverrideAppsettingsInProjectDirectory()
    {
        using var backend = new TemporaryDirectory();
        backend.Write("src/WebApi/override-appsettings.json", "{}");
        Assert.Throws<CliException>(() =>
            AppEnvironment.BuildAppEnvironment("api", backend.Root, Path.Combine(backend.Root, "src", "WebApi"), "lab-local"));
    }

    [Fact]
    public void PlansExpectedServicesByFlagsWithoutCrashingOnMissingFrontend()
    {
        using var backend = new TemporaryDirectory();
        using var tooling = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/audit" } }
              ] }
            }
            """);
        backend.Write("src/WorkerApp/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "encounter-import-queue", "Configuration": { "QueueUrl": "https://sqs/0/import" } }
              ] }
            }
            """);
        backend.Write("src/BillingRules/BillingRules.WorkerApp/appsettings.json", "{}");

        var defaultServices = LocalStack.PlanServices(CliOptions.Parse(["up", "--detach"]), backend.Root, tooling.Root, "lab-local", null);
        Assert.Equal(["audit-inbox", "api"], defaultServices.Select(s => s.Name));

        var noAudit = LocalStack.PlanServices(CliOptions.Parse(["up", "--no-audit", "--detach"]), backend.Root, tooling.Root, "lab-local", null);
        Assert.Equal(["api"], noAudit.Select(s => s.Name));

        var withWorkerAndBr = LocalStack.PlanServices(
            CliOptions.Parse(["up", "--worker-queue", "encounter-import-queue", "--with-billing-rules", "--detach"]),
            backend.Root, tooling.Root, "lab-local", null);
        Assert.Equal(["audit-inbox", "api", "worker-app", "billing-rules-worker"], withWorkerAndBr.Select(s => s.Name));

        // --full without a configured frontend still succeeds without throwing.
        var fullNoFrontend = LocalStack.PlanServices(CliOptions.Parse(["up", "--full", "--detach"]), backend.Root, tooling.Root, "lab-local", null);
        Assert.Equal(["audit-inbox", "api", "billing-rules-worker"], fullNoFrontend.Select(s => s.Name));
    }

    [Fact]
    public void ConsoleLogsReadAndFilterServiceLogFiles()
    {
        using var state = new TemporaryDirectory();
        state.Write("logs/api.log", "line 1 info\nline 2 ERROR boom\nline 3 done\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var stack = new LocalStack(state.Root, new ProcessRunner(CancellationToken.None), new ConsoleOutput(false, stdout, stderr));

        var exit = stack.ConsoleLogs("api", 10, "error", json: false);
        Assert.Equal(0, exit);
        Assert.Equal("line 2 ERROR boom", stdout.ToString().Trim());
    }

    [Fact]
    public void ParsesWorkerStatusDownAndHelpOptions()
    {
        var worker = CliOptions.Parse(["worker", "encounter-import-queue", "--no-build", "--json"]);
        Assert.Equal("worker", worker.Command);
        Assert.Equal("encounter-import-queue", worker.Target);
        Assert.True(worker.Has("--no-build"));
        Assert.True(worker.Json);

        var workerList = CliOptions.Parse(["worker", "--list", "--json"]);
        Assert.Equal("worker", workerList.Command);
        Assert.True(workerList.Has("--list"));

        var workerHelp = CliOptions.Parse(["worker", "--help"]);
        Assert.True(workerHelp.Help);
        Assert.Equal("worker", workerHelp.Command);

        Assert.Throws<CliException>(() => CliOptions.Parse(["worker"]));

        var tracesOpts = CliOptions.Parse(["traces", "--grep", "providers", "--all-sessions", "--all-spans"]);
        Assert.Equal("providers", tracesOpts.Value("--grep"));
        Assert.True(tracesOpts.Has("--all-sessions"));
        Assert.True(tracesOpts.Has("--all-spans"));

        var downDrop = CliOptions.Parse(["down", "--drop-db", "--json"]);
        Assert.True(downDrop.Has("--drop-db"));

        var status = CliOptions.Parse(["status", "--json"]);
        Assert.Equal("status", status.Command);

        var consoleLogs = CliOptions.Parse(["logs", "--console", "--service", "worker-app", "--limit", "25"]);
        Assert.True(consoleLogs.Has("--console"));
    }

    [Fact]
    public void ParsesAndAppliesFeatureAndEnvOverridesOnUp()
    {
        var options = CliOptions.Parse([
            "up", "--detach",
            "--feature", "enable_unpriced_charges=true",
            "--feature=enable_gps_coordinates=FALSE",
            "--env", "FeatureManagement__Enabled=true",
            "--env", "AwsAppConfig__Endpoint=http://127.0.0.1:2772"
        ]);
        var overrides = CliOptions.ParseEnvironmentOverrides(options);
        Assert.Equal("true", overrides["FeatureFlags__enable_unpriced_charges"]);
        Assert.Equal("false", overrides["FeatureFlags__enable_gps_coordinates"]);
        Assert.Equal("true", overrides["FeatureManagement__Enabled"]);
        Assert.Equal("http://127.0.0.1:2772", overrides["AwsAppConfig__Endpoint"]);

        using var backend = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-audit-dev" } }
              ] }
            }
            """);
        backend.Write("src/WorkerApp/appsettings.json", """{ "QueueManager": { "queues": [] } }""");
        using var tooling = new TemporaryDirectory();
        var specs = LocalStack.PlanServices(options, backend.Root, tooling.Root, "feature-test-db", local: null);
        var api = Assert.Single(specs, s => s.Name == "api");
        Assert.Equal("true", api.Environment["FeatureFlags__enable_unpriced_charges"]);
        Assert.Equal("false", api.Environment["FeatureFlags__enable_gps_coordinates"]);
        Assert.Equal("true", api.Environment["FeatureManagement__Enabled"]);
        Assert.Equal("http://127.0.0.1:2772", api.Environment["AwsAppConfig__Endpoint"]);

        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--feature", "enable_unpriced_charges"]));
        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--feature", "enable_unpriced_charges=yes"]));
        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--env", "=missing-key"]));
        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--env", "NO_EQUALS"]));
    }

    [Fact]
    public void LogsAcceptsIgnoreCaseFlagBeforeOrAfterGrep()
    {
        var before = CliOptions.Parse(["logs", "-i", "--grep", "appconfig"]);
        Assert.True(before.Has("--ignore-case"));
        Assert.Equal("appconfig", before.Value("--grep"));

        var after = CliOptions.Parse(["logs", "--grep", "-i", "appconfig"]);
        Assert.True(after.Has("--ignore-case"));
        Assert.Equal("appconfig", after.Value("--grep"));

        var longFlag = CliOptions.Parse(["logs", "--ignore-case", "--grep", "AppConfig"]);
        Assert.True(longFlag.Has("--ignore-case"));
        Assert.Equal("AppConfig", longFlag.Value("--grep"));
    }

    [Fact]
    public void SelectsSessionDetachingLauncherOnUnix()
    {
        var spec = new ServiceSpec("api", ["dotnet", "app.dll"], Path.GetTempPath(), new Dictionary<string, string>(), 5001, null, null);

        var setsid = LocalStack.BuildUnixDetachedStartInfo(spec, "/tmp/api.log", p => p == "/usr/bin/setsid");
        Assert.Equal("/usr/bin/setsid", setsid.FileName);
        Assert.Equal(["/bin/sh", "-c", "trap '' HUP; exec \"$@\" > \"$E2_LOG_FILE\" 2>&1 < /dev/null", "_", "dotnet", "app.dll"], setsid.ArgumentList);
        Assert.Equal("/tmp/api.log", setsid.Environment["E2_LOG_FILE"]);

        var perl = LocalStack.BuildUnixDetachedStartInfo(spec, "/tmp/api.log", p => p == "/usr/bin/perl");
        Assert.Equal("/usr/bin/perl", perl.FileName);
        Assert.Contains("--", perl.ArgumentList);
        Assert.Equal(["dotnet", "app.dll"], perl.ArgumentList.TakeLast(2));

        var sh = LocalStack.BuildUnixDetachedStartInfo(spec, "/tmp/api.log", _ => false);
        Assert.Equal("/bin/sh", sh.FileName);
        Assert.Equal(["dotnet", "app.dll"], sh.ArgumentList.TakeLast(2));
    }

    [Fact]
    public async Task DetachedProcessRunsInItsOwnProcessGroupOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TemporaryDirectory();
        var logPath = Path.Combine(dir.Root, "child.log");
        var spec = new ServiceSpec(
            "sleep-test",
            ["/bin/sh", "-c", "echo detached-ok; sleep 30"],
            dir.Root,
            new Dictionary<string, string>(),
            Port: null,
            Url: null,
            HealthUrl: null);

        var pid = LocalStack.StartDetachedProcess(spec, logPath);
        try
        {
            var runner = new ProcessRunner(CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(3);
            int? pgid = null;
            while (DateTime.UtcNow < deadline)
            {
                var ps = await runner.RunAsync(["/bin/ps", "-o", "pgid=", "-p", pid.ToString()], dir.Root, timeoutSeconds: 5);
                if (ps.Ok && int.TryParse(ps.Output.Trim(), out var parsed) && parsed == pid && File.Exists(logPath) &&
                    (await File.ReadAllTextAsync(logPath)).Contains("detached-ok", StringComparison.Ordinal))
                {
                    pgid = parsed;
                    break;
                }
                await Task.Delay(50);
            }

            Assert.Equal(pid, pgid);
        }
        finally
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById(pid);
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
            catch
            {
                // Already exited.
            }
        }
    }

    [Theory]
    [InlineData("dotnet", "dotnet")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\Program Files\nodejs\node.exe", "\"C:\\Program Files\\nodejs\\node.exe\"")]
    [InlineData(@"C:\dir with space\", "\"C:\\dir with space\\\\\"")]
    [InlineData("a&b", "\"a&b\"")]
    [InlineData(@"C:\a,b\node.exe", "\"C:\\a,b\\node.exe\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    public void QuotesArgumentsForCmd(string value, string expected)
    {
        Assert.Equal(expected, LocalStack.QuoteForCmd(value));
    }

    [Fact]
    public async Task DetachedProcessReturnsWithoutWaitingForTheServiceOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TemporaryDirectory();
        var workDir = Directory.CreateDirectory(Path.Combine(dir.Root, "work dir")).FullName;
        var logPath = Path.Combine(dir.Root, "log dir", "svc.log");
        var spec = new ServiceSpec(
            "ping-test",
            ["ping", "-n", "30", "127.0.0.1"],
            workDir,
            new Dictionary<string, string>(),
            Port: null,
            Url: null,
            HealthUrl: null);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var pid = LocalStack.StartDetachedProcess(spec, logPath);
        stopwatch.Stop();
        try
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15),
                $"StartDetachedProcess waited {stopwatch.Elapsed} for a 30-second service.");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            var logged = false;
            while (!logged && DateTime.UtcNow < deadline)
            {
                logged = LocalStack.ReadServiceLogLines(logPath).Any(line => line.Contains("127.0.0.1", StringComparison.Ordinal));
                await Task.Delay(100);
            }
            Assert.True(logged, "Service output never reached the log file.");

            using var process = System.Diagnostics.Process.GetProcessById(pid);
            Assert.False(process.HasExited);
        }
        finally
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById(pid);
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(5000);
            }
            catch
            {
                // Already exited.
            }
        }
    }

    [Fact]
    public void ParsesNetstatListenersOnRequestedPorts()
    {
        const string output =
            "\r\nActive Connections\r\n\r\n" +
            "  Proto  Local Address          Foreign Address        State           PID\r\n" +
            "  TCP    0.0.0.0:135            0.0.0.0:0              LISTENING       1000\r\n" +
            "  TCP    127.0.0.1:5001         0.0.0.0:0              LISTENING       4242\r\n" +
            "  TCP    127.0.0.1:5001         127.0.0.1:60000        ESTABLISHED     4242\r\n" +
            "  TCP    127.0.0.1:60000        127.0.0.1:5001         ESTABLISHED     777\r\n" +
            "  TCP    [::1]:5001             [::]:0                 ABHÖREN         4242\r\n" +
            "  TCP    [::]:5088              [::]:0                 LISTENING       31\r\n" +
            "  UDP    0.0.0.0:5001           *:*                                    55\r\n";

        var listeners = LocalStack.ParseNetstatOutput(output, [5001, 5088], pid => pid == 4242 ? "dotnet" : "AuditInbox");

        Assert.Equal([new PortListener(5001, 4242, "dotnet"), new PortListener(5088, 31, "AuditInbox")], listeners);
    }

    [Fact]
    public void QuotesWindowsDetachedArgumentsWithSpacesAndReadsStderrSidecar()
    {
        var spec = new ServiceSpec(
            "api",
            ["dotnet", @"C:\Users\Jane Doe\ems2\WebApi.dll", "--urls=http://127.0.0.1:5001"],
            @"C:\Users\Jane Doe\ems2",
            new Dictionary<string, string>(),
            5001, null, null);

        var script = LocalStack.BuildWindowsDetachedScript(spec, @"C:\Users\Jane Doe\logs\api.log");
        Assert.Equal(
            "$p = Start-Process -FilePath 'cmd.exe' -ArgumentList " +
            "'/d /s /c \"dotnet \"C:\\Users\\Jane Doe\\ems2\\WebApi.dll\" \"--urls=http://127.0.0.1:5001\" " +
            "> \"C:\\Users\\Jane Doe\\logs\\api.log\" 2>&1\"' " +
            "-WorkingDirectory 'C:\\Users\\Jane Doe\\ems2' -WindowStyle Hidden -PassThru; Write-Output $p.Id",
            script);
        // Redirect parameters make PowerShell hand the launcher's stdout pipe to the service (see BuildWindowsDetachedScript).
        Assert.DoesNotContain("-Redirect", script);

        using var state = new TemporaryDirectory();
        state.Write("logs/api.log", "started\n");
        state.Write("logs/api.log.err", "Unhandled exception: boom\n");
        var tail = LocalStack.ReadLogTail(Path.Combine(state.Root, "logs", "api.log"));
        Assert.Contains("started", tail);
        Assert.Contains("Unhandled exception: boom", tail);

        var stdout = new StringWriter();
        var stack = new LocalStack(state.Root, new ProcessRunner(CancellationToken.None), new ConsoleOutput(false, stdout, TextWriter.Null));
        Assert.Equal(0, stack.ConsoleLogs("api", 10, "boom", json: false));
        Assert.Equal("Unhandled exception: boom", stdout.ToString().Trim());
    }

    [Fact]
    public void AuditInboxEnvironmentSetsDataDirectoryUnderStateDirectory()
    {
        using var backend = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-audit-dev" } }
              ] }
            }
            """);

        var env = AppEnvironment.BuildAuditInboxEnvironment(backend.Root, "lab-local");
        Assert.Equal(Path.Combine(LocalStack.StateDirectory(), "audit-inbox"), env["AuditInbox__DataDirectory"]);
    }

    [Fact]
    public void FrontendSpecDetectsYarnChecksNvmrcMajorAndSupportsNodeOverride()
    {
        using var frontend = new TemporaryDirectory();
        frontend.Write("yarn.lock", "");
        frontend.Write(".nvmrc", "20.19.0\n");

        // Node version mismatch fails fast even before node_modules is installed.
        var earlyMismatch = Assert.Throws<CliException>(() =>
            LocalStack.PlanFrontendSpec(frontend.Root, _ => null, _ => "v24.1.0"));
        Assert.Contains("Node 20", earlyMismatch.Message);
        Assert.Contains("v24.1.0", earlyMismatch.Message);
        Assert.Contains("E2_NODE_BIN", earlyMismatch.Message);

        // Once Node matches, missing Angular CLI suggests yarn install.
        var missing = Assert.Throws<CliException>(() =>
            LocalStack.PlanFrontendSpec(frontend.Root, _ => null, _ => "v20.19.0"));
        Assert.Contains("yarn install", missing.Message);

        frontend.Write("node_modules/@angular/cli/bin/ng.js", "");

        // Matching node on PATH works without any version-manager crawling.
        var pathSpec = LocalStack.PlanFrontendSpec(frontend.Root, _ => null, _ => "v20.19.0");
        Assert.Equal("node", pathSpec.Command[0]);

        // Missing or unrunnable node fails fast.
        var missingNode = Assert.Throws<CliException>(() =>
            LocalStack.PlanFrontendSpec(frontend.Root, _ => null, _ => null));
        Assert.Contains("Node 20", missingNode.Message);

        // E2_NODE_BIN overrides the executable and prepends its directory to PATH.
        using var fakeBin = new TemporaryDirectory();
        var customNode = fakeBin.Write(OperatingSystem.IsWindows() ? "node.exe" : "node", "");
        var overrideSpec = LocalStack.PlanFrontendSpec(
            frontend.Root,
            key => key switch { "E2_NODE_BIN" => customNode, "PATH" => "/usr/bin", _ => null },
            exe => exe == customNode ? "v20.19.0" : null);
        Assert.Equal(customNode, overrideSpec.Command[0]);
        Assert.StartsWith(Path.GetDirectoryName(customNode)!, overrideSpec.Environment["PATH"]);

        // Non-existent rooted E2_NODE_BIN fails fast.
        var badOverride = Assert.Throws<CliException>(() => LocalStack.PlanFrontendSpec(
            frontend.Root,
            key => key == "E2_NODE_BIN" ? Path.Combine(fakeBin.Root, "missing-node") : null,
            _ => "v20.19.0"));
        Assert.Contains("does not exist", badOverride.Message);
    }

    [Fact]
    public async Task ParsesLsofFieldOutputAndReportsUnmanagedListenersInStatusAndConflicts()
    {
        var listeners = LocalStack.ParseLsofFieldOutput("p12345\ncdotnet\nn127.0.0.1:5001\nn[::1]:5001\np999\ncAuditInbox\nn*:5088\n");
        Assert.Equal(2, listeners.Length);
        Assert.Equal(new PortListener(5001, 12345, "dotnet"), listeners[0]);
        Assert.Equal(new PortListener(5088, 999, "AuditInbox"), listeners[1]);

        using var state = new TemporaryDirectory();
        var stdout = new StringWriter();
        var stack = new LocalStack(
            state.Root,
            new ProcessRunner(CancellationToken.None),
            new ConsoleOutput(json: true, stdout, TextWriter.Null),
            portsInUse: _ => true,
            portListeners: _ => [new PortListener(5001, 12345, "dotnet")]);

        Assert.Equal(0, await stack.StatusAsync(json: true));
        Assert.Contains("\"unmanagedListeners\"", stdout.ToString());
        Assert.Contains("12345", stdout.ToString());
    }

    [Fact]
    public void ParsesFrontendAndSeedSchemaSearchOptions()
    {
        var start = CliOptions.Parse(["frontend", "../EMSmart2.0-Client-Application", "--wait-timeout", "180", "--json"]);
        Assert.Equal("frontend", start.Command);
        Assert.True(start.HasTarget);
        Assert.Equal("../EMSmart2.0-Client-Application", start.Target);
        Assert.Equal(180, start.WaitTimeoutSeconds);

        var stop = CliOptions.Parse(["frontend", "--stop", "--json"]);
        Assert.True(stop.Has("--stop"));
        Assert.False(stop.HasTarget);

        Assert.Throws<CliException>(() => CliOptions.Parse(["frontend", "../front", "--stop"]));

        var search = CliOptions.Parse(["seed-schema", "--search", "vital", "--json"]);
        Assert.Equal(["schema", "--search", "vital", "--json"], DotnetProjects.SeederArguments(search));

        Assert.Throws<CliException>(() => CliOptions.Parse(["seed-schema", "--entity", "Encounter", "--search", "vital"]));
    }

    [Fact]
    public async Task UpFailsFastOnOccupiedPortsBeforeRunningDbInitOrBuild()
    {
        using var state = new TemporaryDirectory();
        using var backend = new TemporaryDirectory();
        using var tooling = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-audit-dev" } }
              ] }
            }
            """);

        var output = new ConsoleOutput(json: false, TextWriter.Null, TextWriter.Null);
        var runner = new ProcessRunner(CancellationToken.None);
        var stack = new LocalStack(
            state.Root,
            runner,
            output,
            portsInUse: ports => ports.Contains(5001),
            portListeners: _ => [new PortListener(5001, 4242, "dotnet")]);

        var postgres = new Postgres(runner);
        var cache = new MigrationCache(runner, backend.Root, tooling.Root, output);
        var floci = new Floci(backend.Root, tooling.Root, output);
        var database = new DatabaseCommands(backend.Root, postgres, cache, floci, output, CancellationToken.None);
        var projects = new DotnetProjects(runner, tooling.Root, backend.Root, output, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<CliException>(() => stack.UpAsync(
            CliOptions.Parse(["up", "--db", "fastfail-local", "--detach"]),
            backend.Root, tooling.Root, local: null, postgres, database, projects, CancellationToken.None));

        Assert.Contains("5001 (pid 4242, dotnet)", ex.Message);
        Assert.Contains("e2 down only stops stacks started by e2", ex.Message);
    }

    [Fact]
    public async Task RestartPlansMergedOverridesKeepsLiveFrontendAndHandlesClearAndNoFrontend()
    {
        var parsed = CliOptions.Parse(["restart", "--feature", "approval_rules_block_override=false", "--build", "--json"]);
        Assert.Equal("restart", parsed.Command);
        Assert.True(parsed.Has("--build"));
        Assert.Throws<CliException>(() => CliOptions.Parse(["restart", "--frontend", "../front", "--no-frontend"]));

        using var backend = new TemporaryDirectory();
        using var tooling = new TemporaryDirectory();
        using var frontend = new TemporaryDirectory();
        backend.Write("src/WebApi/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "audit-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-audit-dev" } }
              ] }
            }
            """);
        backend.Write("src/WorkerApp/appsettings.json", """
            {
              "QueueManager": { "queues": [
                { "Id": "worker-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-worker-dev" } },
                { "Id": "encounter-import-queue", "Configuration": { "QueueUrl": "https://sqs/0/emsmart2-import-dev" } }
              ] }
            }
            """);
        frontend.Write("node_modules/@angular/cli/bin/ng.js", "");

        var state = new StackState(
            backend.Root,
            "am21789-local",
            DateTimeOffset.UtcNow,
            [
                new ServiceRecord("audit-inbox", 101, "http://127.0.0.1:5088", "http://127.0.0.1:5088/health", "/tmp/audit.log"),
                new ServiceRecord("api", 102, "http://127.0.0.1:5001", "http://127.0.0.1:5001/_health/ready", "/tmp/api.log"),
                new ServiceRecord("worker-app", 103, null, null, "/tmp/worker.log", "worker-queue"),
                new ServiceRecord("frontend", 104, "http://localhost:4200", "http://127.0.0.1:4200/", "/tmp/frontend.log")
            ],
            PublishAuditLogs: true,
            EnvOverrides: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["FeatureFlags__approval_rules"] = "true",
                ["FeatureFlags__approval_rules_block_override"] = "true"
            },
            FrontendPath: frontend.Root);

        // Flipping one flag preserves the rest, keeps the live frontend running, and restarts backend services.
        var plan = LocalStack.PlanRestart(
            state,
            CliOptions.Parse(["restart", "--feature", "approval_rules_block_override=false"]),
            tooling.Root,
            isAlive: pid => pid == 104);
        Assert.Equal(["audit-inbox", "api", "worker-app"], plan.SpecsToStart.Select(s => s.Name));
        Assert.Equal(["audit-inbox", "api", "worker-app"], plan.ServicesToStop.Select(s => s.Name));
        Assert.Equal(["frontend"], plan.KeptServices.Select(s => s.Name));
        Assert.Equal("true", plan.EnvOverrides["FeatureFlags__approval_rules"]);
        Assert.Equal("false", plan.EnvOverrides["FeatureFlags__approval_rules_block_override"]);
        var apiSpec = Assert.Single(plan.SpecsToStart, s => s.Name == "api");
        Assert.Equal("false", apiSpec.Environment["FeatureFlags__approval_rules_block_override"]);
        Assert.Equal("true", apiSpec.Environment["FeatureFlags__approval_rules"]);

        // --clear-overrides drops prior flags; --no-frontend stops the live frontend; --worker-queue switches queue.
        var cleared = LocalStack.PlanRestart(
            state,
            CliOptions.Parse(["restart", "--clear-overrides", "--no-frontend", "--worker-queue", "encounter-import-queue"]),
            tooling.Root,
            isAlive: _ => true);
        Assert.Empty(cleared.EnvOverrides);
        Assert.Empty(cleared.KeptServices);
        Assert.Contains(cleared.ServicesToStop, s => s.Name == "frontend");
        Assert.Null(cleared.FrontendPath);
        Assert.Equal("encounter-import-queue", Assert.Single(cleared.SpecsToStart, s => s.Name == "worker-app").QueueId);

        // If the tracked frontend died, restart brings it back using FrontendPath.
        var crashedFrontend = LocalStack.PlanRestart(
            state,
            CliOptions.Parse(["restart"]),
            tooling.Root,
            isAlive: _ => false,
            readNodeVersion: _ => "v20.19.0");
        Assert.Empty(crashedFrontend.KeptServices);
        Assert.Contains(crashedFrontend.SpecsToStart, s => s.Name == "frontend");

        // Restarting without an active stack fails cleanly.
        using var emptyState = new TemporaryDirectory();
        var stack = new LocalStack(emptyState.Root, new ProcessRunner(CancellationToken.None), new ConsoleOutput(false, TextWriter.Null, TextWriter.Null));
        var noStack = await Assert.ThrowsAsync<CliException>(() => stack.RestartAsync(
            CliOptions.Parse(["restart"]),
            tooling.Root,
            b => new DotnetProjects(new ProcessRunner(CancellationToken.None), tooling.Root, b, new ConsoleOutput(false, TextWriter.Null, TextWriter.Null), CancellationToken.None),
            CancellationToken.None));
        Assert.Contains("No local stack is running", noStack.Message);
    }
}
