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
    [InlineData(@"  17 dotnet C:\dev\ems2\src\WebApi\bin\Debug\WebApi.dll", "api")]
    [InlineData(@"  17 C:\dev\ems2\src\workerapp\WorkerApp.exe", "worker")]
    [InlineData("  17 dotnet run --project src/WorkerApp", "worker")]
    [InlineData("  17 /work/AspirePrototype.AppHost", "aspire")]
    [InlineData("  17 /work/development/audit-inbox/bin/Debug/net10.0/AuditInbox", "audit-inbox")]
    [InlineData(@"  17 dotnet C:\work\development\audit-inbox\AuditInbox.dll", "audit-inbox")]
    [InlineData(@"  17 C:\work\development\aspire-prototype\AppHost\AppHost.exe", "aspire")]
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
}
