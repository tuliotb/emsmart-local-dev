using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class FlociAndDoctorTests
{
    [Fact]
    public void QueuesMergeByIndexAndIncludeWorkerOnlyQueues()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("src/WebApi/appsettings.json", """
            {
                // .NET appsettings supports comments and trailing commas.
                "QueueManager": { "Queues": [
                    {"Id": "q1", "Configuration": {"QueueUrl": "http://x/0/base"}},
                    {"Id": "shared", "Configuration": {"QueueUrl": "http://x/0/shared-web"}},
                ] }
            }
            """);
        directory.Write("src/WebApi/appsettings.Development.json", """
            {
                "queuemanager": { "queues": [
                    {"configuration": {"queueurl": "http://x/0/dev-q1"}},
                    {},
                    {"Id": "dev-only", "Configuration": {"QueueUrl": "http://x/0/dev-only.fifo"}}
                ] }
            }
            """);
        directory.Write("src/WorkerApp/appsettings.json", """
            {
                "QueueManager": { "queues": [
                    {"Id": "shared", "Configuration": {"QueueUrl": "http://x/0/shared-worker"}},
                    {"Id": "worker-only", "Configuration": {"QueueUrl": "http://x/0/worker-only"}}
                ] }
            }
            """);

        var found = Floci.QueueNames(directory.Root);
        Assert.Equal(4, found.Count);
        Assert.Equal("dev-q1", found["q1"]);
        Assert.Equal("shared-web", found["shared"]);
        Assert.Equal("dev-only.fifo", found["dev-only"]);
        Assert.Equal("worker-only", found["worker-only"]);
    }

    [Fact]
    public void DoctorRecommendsComposeIfAnySharedContainerIsDown()
    {
        const string compose = "docker compose -f development/local-development/docker-compose.yml up -d";
        for (var missing = 0; missing < 4; missing++)
        {
            var running = Enumerable.Range(0, 4).Select(index => index != missing);
            Assert.Equal(compose, Doctor.NextStep("fixture-local", running));
        }
        Assert.Equal($"{Program.Launcher} db-init --db fixture-local --json", Doctor.NextStep("fixture-local", [true, true, true, true]));
    }

    [Fact]
    public void LauncherIsRelativeOnlyInsideTheToolingCheckout()
    {
        using var tooling = new TemporaryDirectory();
        tooling.Write(Path.Combine("development", OperatingSystem.IsWindows() ? "e2.cmd" : "e2"), "");
        using var backend = new TemporaryDirectory();

        Assert.Equal(OperatingSystem.IsWindows() ? @".\development\e2.cmd" : "./development/e2", Program.LauncherFor(tooling.Root));
        Assert.Equal("e2", Program.LauncherFor(backend.Root));
    }

    [Fact]
    public void QueueNamesAreScopedDeduplicatedAndKeepFifoSuffixes()
    {
        Assert.Equal("local-a51146d38077-", Floci.QueuePrefix("lab"));
        Assert.NotEqual(Floci.QueuePrefix("lab"), Floci.QueuePrefix("another"));
        Assert.Equal(
            ["local-a51146d38077-emsmart2-identity-verification-dev", "local-a51146d38077-worker.fifo"],
            Floci.ScopedQueueNames("lab", ["worker.fifo", "worker.fifo"]));
    }

    [Theory]
    [InlineData("  17 dotnet run --project src/WebApi/WebApi.csproj", "api")]
    [InlineData(@"  17 dotnet C:\dev\ems2\src\WebApi\bin\Debug\net8.0\EMSmartApi.WebApi.dll", "api")]
    [InlineData(@"  17 C:\dev\ems2\src\workerapp\WorkerApp.exe", "worker")]
    [InlineData("  17 dotnet run --project src/WorkerApp", "worker")]
    [InlineData("  17 /work/development/audit-inbox/bin/Debug/net8.0/AuditInbox.dll", "audit-inbox")]
    [InlineData(@"  17 dotnet C:\work\development\audit-inbox\AuditInbox.dll", "audit-inbox")]
    [InlineData("  17 dotnet BillingRules.WorkerApp.dll", "billing-rules")]
    [InlineData(@"  17 node C:\work\node_modules\@angular\cli\bin\ng.js serve", "frontend")]
    [InlineData("  17 node ./node_modules/@angular/cli/bin/ng.js serve", "frontend")]
    [InlineData("  17\tng serve", "frontend")]
    public void ReadsUnixAndWindowsProcessLines(string line, string name)
    {
        Assert.Equal(new LocalProcess(name, 17), Assert.Single(Doctor.ParseProcesses(line)));
    }

    [Fact]
    public void IgnoresProcessProbesSelfAndMalformedLines()
    {
        var found = Doctor.ParseProcesses("""
            header
              1 grep WorkerApp.dll
              2 e2 doctor WebApi.dll
              3 ps -axo pid=,command= WebApi.dll
              4 powershell Get-CimInstance Win32_Process WebApi.dll
              5 dotnet WebApi.dll
            bad src/WorkerApp
              6
              7 dotnet src/WorkerApp/WorkerApp.dll
            """, excludePid: 5);
        Assert.Equal(new LocalProcess("worker", 7), Assert.Single(found));
    }

    [Fact]
    public void BucketNotificationXmlRoutesImportPrefixesToScopedQueues()
    {
        var queues = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["encounter-external-import-queue"] = "emsmart2-encounter-external-import-dev",
            ["credit-batch-posting-queue"] = "emsmart2-credit-batch-posting-dev",
            ["encounter-notes-queue"] = "emsmart2-encounter-notes-dev"
        };

        var (xml, count) = Floci.BuildBucketNotificationXml("am20778-local", queues, "encounter/external-import-requests");
        var prefix = Floci.QueuePrefix("am20778-local");

        Assert.Equal(3, count);
        Assert.Contains($"arn:aws:sqs:us-east-1:000000000000:{prefix}emsmart2-encounter-external-import-dev", xml);
        Assert.Contains("<Value>encounter/external-import-requests/</Value>", xml);
        Assert.Contains($"arn:aws:sqs:us-east-1:000000000000:{prefix}emsmart2-credit-batch-posting-dev", xml);
        Assert.Contains("<Value>import-credit-batches/input/</Value>", xml);
        Assert.Contains($"arn:aws:sqs:us-east-1:000000000000:{prefix}emsmart2-encounter-notes-dev", xml);
        Assert.Contains("<Value>import-encounter-notes/input/</Value>", xml);
    }

    [Fact]
    public void FindOrphanedQueueUrlsKeepsActiveDatabasesAndIgnoresUnscopedQueues()
    {
        var activePrefix = Floci.QueuePrefix("active-local");
        var stalePrefix = Floci.QueuePrefix("deleted-local");
        string[] urls =
        [
            $"http://127.0.0.1:4566/000000000000/{activePrefix}emsmart2-api-worker-dev",
            $"http://127.0.0.1:4566/000000000000/{stalePrefix}emsmart2-api-worker-dev",
            "http://127.0.0.1:4566/000000000000/manual-custom-queue"
        ];

        var orphaned = Floci.FindOrphanedQueueUrls(urls, ["postgres", "active-local", "emsmart_tpl_abc_def"]);

        Assert.Equal([$"http://127.0.0.1:4566/000000000000/{stalePrefix}emsmart2-api-worker-dev"], orphaned);
    }

    [Fact]
    public void FeatureValidationRejectsPascalCaseAliasAndWarnsOnUnknownUppercase()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("src/WebApi/appsettings.Development.json", """
            {
              "FeatureFlags": {
                "enable_mileage_reconciliation": true
              }
            }
            """);
        directory.Write("integration/EmsmartCommon/src/AppConfig/Services/FeatureFlags.cs", """
            namespace EMSmartCommon.AppConfig.Services;
            public static class FeatureFlags
            {
                public const string EnableLabels = "enable_labels";
            }
            """);

        using var err = new StringWriter();
        var output = new ConsoleOutput(json: false, TextWriter.Null, err);

        // Exact snake_case passes cleanly.
        AppEnvironment.ValidateFeatureOverrides(directory.Root, new Dictionary<string, string>
        {
            ["FeatureFlags__enable_mileage_reconciliation"] = "false",
            ["FeatureFlags__enable_labels"] = "true",
            ["FeatureFlags__brand_new_pr_flag"] = "true"
        }, output);
        Assert.Equal("", err.ToString());

        // PascalCase matching a known snake_case flag throws with the real key.
        var ex1 = Assert.Throws<CliException>(() => AppEnvironment.ValidateFeatureOverrides(directory.Root,
            new Dictionary<string, string> { ["FeatureFlags__EnableMileageReconciliation"] = "false" }, output));
        Assert.Contains("enable_mileage_reconciliation", ex1.Message);

        // C# constant name from FeatureFlags.cs throws with the real key.
        var ex2 = Assert.Throws<CliException>(() => AppEnvironment.ValidateFeatureOverrides(directory.Root,
            new Dictionary<string, string> { ["FeatureFlags__EnableLabels"] = "false" }, output));
        Assert.Contains("enable_labels", ex2.Message);

        // Unknown uppercase flag warns on stderr without blocking.
        AppEnvironment.ValidateFeatureOverrides(directory.Root,
            new Dictionary<string, string> { ["FeatureFlags__BrandNewFlag"] = "true" }, output);
        Assert.Contains("brand_new_flag", err.ToString());
    }

    [Fact]
    public void ParsesDockerContainerPortsAndDetectsLegacyComposeAndBackendIssues()
    {
        var ports = Postgres.ParseContainerPorts(
            "local-development-db-1\t127.0.0.1:5433->5432/tcp\n" +
            "local-development-localstack-1\t127.0.0.1:4566->4566/tcp\n" +
            "local-development-otel-1\t0.0.0.0:3000->3000/tcp, 0.0.0.0:4317->4317/tcp\n");
        var containerIssues = Doctor.FindContainerIssues(ports);
        Assert.Equal(2, containerIssues.Length);
        Assert.Contains(containerIssues, issue => issue.Contains("local-development-localstack-1", StringComparison.Ordinal));
        Assert.Contains(containerIssues, issue => issue.Contains("3100", StringComparison.Ordinal));

        var healthyPorts = Postgres.ParseContainerPorts(
            "local-development-db-1\t127.0.0.1:5433->5432/tcp\n" +
            "local-development-aws-1\t127.0.0.1:4566->4566/tcp\n" +
            "local-development-otel-1\t127.0.0.1:3000->3000/tcp, 127.0.0.1:3100->3100/tcp\n");
        Assert.Empty(Doctor.FindContainerIssues(healthyPorts));

        using var backend = new TemporaryDirectory();
        backend.Write(".gitmodules", "[submodule \"integration/EmsmartCommon\"]\n");
        backend.Write("src/Infrastructure/Infrastructure.csproj", "<Project />");
        var missingIssues = Doctor.FindBackendIssues(backend.Root);
        Assert.Equal(2, missingIssues.Length);
        Assert.Contains(missingIssues, issue => issue.Contains("submodule update --init --recursive", StringComparison.Ordinal));
        Assert.Contains(missingIssues, issue => issue.Contains("PR #6092", StringComparison.Ordinal));

        backend.Write("integration/EmsmartCommon/src/EMSmartCommon.csproj", "<Project />");
        backend.Write("src/Infrastructure/LocalDevelopment/LocalDevelopmentInfrastructureServices.cs", "");
        Assert.Empty(Doctor.FindBackendIssues(backend.Root));
    }

    [Fact]
    public void ParsesPruneCommandOptions()
    {
        var options = CliOptions.Parse(["prune", "--dry-run", "--json"]);
        Assert.Equal("prune", options.Command);
        Assert.True(options.Has("--dry-run"));
        Assert.True(options.Json);
    }
}
