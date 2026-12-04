using System.Net;
using System.Net.Sockets;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class AspireStackTests
{
    [Fact]
    public void DetectsAnActualLoopbackListener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.True(AspireStack.PortsInUse(port));
        listener.Stop();
        Assert.False(AspireStack.PortsInUse(port));
    }

    [Fact]
    public void BuildsPinnedAspire17CliCommands()
    {
        var start = AspireStack.StartArguments("AppHost.csproj", ["--Emsmart:Database=lab-local"]);
        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "start", "--apphost", "AppHost.csproj",
                "--format", "Json", "--non-interactive", "--", "--Emsmart:Database=lab-local"],
            start);

        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "wait", "api", "--status", "healthy", "--timeout", "90"],
            AspireStack.WaitArguments("api", "healthy", 90));

        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "stop", "--apphost", "AppHost.csproj"],
            AspireStack.StopArguments("AppHost.csproj"));

        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "describe", "--format", "Json"],
            AspireStack.DescribeArguments(json: true));

        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "resource", "worker-app", "select-queue",
                "--queue", "encounter-import-queue", "--non-interactive"],
            AspireStack.SwitchWorkerQueueArguments("encounter-import-queue"));
    }

    [Fact]
    public void BuildsConsoleLogsCommandForSingleOrAllResources()
    {
        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "logs", "worker-app", "--tail", "50", "--timestamps", "--search", "error", "--format", "Json"],
            AspireStack.ConsoleLogsArguments("worker-app", 50, "error", json: true));

        Assert.Equal(
            ["dnx", AspireStack.AspireCliPackage, "--yes", "--", "logs", "--tail", "100", "--timestamps"],
            AspireStack.ConsoleLogsArguments("all", 100, null, json: false));
    }

    [Fact]
    public void ParsesAspireStartJsonWithBannerNoiseAndRedactsToken()
    {
        const string output = """
            Skipping NuGet package signature verification.
            Starting Aspire AppHost in the background...
            {
              "appHostPath": "/tmp/AppHost.csproj",
              "appHostPid": 4242,
              "cliPid": 4240,
              "dashboardUrl": "http://127.0.0.1:15173/login?t=secret123",
              "logFile": "/tmp/cli.log"
            }
            """;

        var parsed = AspireStack.ParseStartOutput(output);
        Assert.Equal(4242, parsed.AppHostPid);
        Assert.Equal("http://127.0.0.1:15173/login?t=[redacted]", parsed.DashboardUrl);
        Assert.Equal("/tmp/cli.log", parsed.LogFile);
    }

    [Fact]
    public void ExtractsJsonArraysAndObjectsFromCliOutput()
    {
        Assert.Equal("[{\"name\":\"api\"}]", AspireStack.ExtractJsonPayload("Scanning...\n[{\"name\":\"api\"}]\n"));
        Assert.Throws<CliException>(() => AspireStack.ExtractJsonPayload("No json here"));
    }

    [Fact]
    public void ParsesWorkerAndStatusCliOptions()
    {
        var worker = CliOptions.Parse(["worker", "encounter-import-queue", "--json"]);
        Assert.Equal("worker", worker.Command);
        Assert.Equal("encounter-import-queue", worker.Target);
        Assert.True(worker.Json);

        Assert.Throws<CliException>(() => CliOptions.Parse(["worker"]));

        var status = CliOptions.Parse(["status", "--json"]);
        Assert.Equal("status", status.Command);

        var consoleLogs = CliOptions.Parse(["logs", "--console", "--service", "worker-app", "--limit", "25"]);
        Assert.True(consoleLogs.Has("--console"));
    }
}
