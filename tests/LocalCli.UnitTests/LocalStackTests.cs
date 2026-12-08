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
        Assert.Contains("'\"C:\\Users\\Jane Doe\\ems2\\WebApi.dll\"'", script);
        Assert.Contains("'--urls=http://127.0.0.1:5001'", script);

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
    public void FrontendSpecDetectsYarnAndResolvesNvmrcNodeVersion()
    {
        using var frontend = new TemporaryDirectory();
        frontend.Write("yarn.lock", "");
        var missing = Assert.Throws<CliException>(() => LocalStack.PlanFrontendSpec(frontend.Root));
        Assert.Contains("yarn install", missing.Message);

        frontend.Write("node_modules/@angular/cli/bin/ng.js", "");
        frontend.Write(".nvmrc", "20.19.0\n");

        using var fakeHome = new TemporaryDirectory();
        var nodeRel = OperatingSystem.IsWindows()
            ? ".local/share/fnm/node-versions/v20.19.0/installation/node.exe"
            : ".local/share/fnm/node-versions/v20.19.0/installation/bin/node";
        var expectedNode = fakeHome.Write(nodeRel, "");

        var spec = LocalStack.PlanFrontendSpec(frontend.Root, fakeHome.Root, key => key == "PATH" ? "/usr/bin" : null);
        Assert.Equal(expectedNode, spec.Command[0]);
        Assert.StartsWith(Path.GetDirectoryName(expectedNode)!, spec.Environment["PATH"]);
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
        var start = CliOptions.Parse(["frontend", "../front/aspire-local", "--wait-timeout", "180", "--json"]);
        Assert.Equal("frontend", start.Command);
        Assert.True(start.HasTarget);
        Assert.Equal("../front/aspire-local", start.Target);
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
}
