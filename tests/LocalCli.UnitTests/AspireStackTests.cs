using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class AspireStackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DownCleansMissingOrStaleState(bool stale)
    {
        using var directory = new TemporaryDirectory();
        using var process = Process.GetCurrentProcess();
        var state = new StackState(process.Id, directory.Root, "lab", "api", 5001, 15173, "",
            DateTimeOffset.UnixEpoch);
        if (stale)
        {
            directory.Write("stack.json", JsonSerializer.Serialize(state));
        }

        using var stdout = new StringWriter();
        var stack = new AspireStack(directory.Root, new ProcessRunner(CancellationToken.None),
            new ConsoleOutput(true, stdout, TextWriter.Null), portsInUse: () => false);
        Assert.Equal(0, await stack.DownAsync());
        using var result = JsonDocument.Parse(stdout.ToString());
        Assert.True(result.RootElement.GetProperty("alreadyStopped").GetBoolean());
        Assert.False(File.Exists(Path.Combine(directory.Root, "stack.json")));
    }

    [Fact]
    public async Task DownRefusesToStopAnUnrelatedPid()
    {
        using var directory = new TemporaryDirectory();
        using var process = Process.GetCurrentProcess();
        var state = new StackState(process.Id, directory.Root, "lab", "api", 5001, 15173, "",
            process.StartTime.ToUniversalTime());
        var statePath = directory.Write("stack.json", JsonSerializer.Serialize(state));

        var stack = new AspireStack(directory.Root, new ProcessRunner(CancellationToken.None),
            new ConsoleOutput(true, TextWriter.Null, TextWriter.Null), portsInUse: () => false);
        var error = await Assert.ThrowsAsync<CliException>(stack.DownAsync);
        Assert.Contains("does not match the recorded Aspire launcher", error.Message);
        Assert.True(File.Exists(statePath));
    }

    [Fact]
    public async Task DownLeavesAnUntrackedListenerAlone()
    {
        using var directory = new TemporaryDirectory();
        var stack = new AspireStack(directory.Root, new ProcessRunner(CancellationToken.None),
            new ConsoleOutput(true, TextWriter.Null, TextWriter.Null), portsInUse: () => true);

        var error = await Assert.ThrowsAsync<CliException>(stack.DownAsync);
        Assert.Contains("original launcher", error.Message);
    }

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
    public void LauncherCommandMustMatchDatabaseBackendAndProfile()
    {
        const string backend = "/work tree";
        var state = new StackState(123, backend, "lab", "api", 5001, 15173, "", DateTimeOffset.UtcNow);
        const string command = "dotnet run --project . -- --Emsmart:Backend=/work tree --Emsmart:Database=lab --Emsmart:Profile=api";

        Assert.True(AspireStack.IsAppHostCommand("dotnet", command, state));
        Assert.False(AspireStack.IsAppHostCommand("other", command, state));
        Assert.False(AspireStack.IsAppHostCommand("dotnet", command, state with { Db = "other" }));
    }

    [Fact]
    public void ContainsBackendAppProcessMatchesOnlyTargetWorktreeApps()
    {
        var backend = Path.Combine(Path.GetTempPath(), "ems2-feature");
        var other = Path.Combine(Path.GetTempPath(), "ems2-other");
        var listing = string.Join('\n',
            $"43609 {Path.Combine(backend, "src", "WebApi", "bin", "Debug", "net8.0", "EMSmartApi.WebApi")}",
            $"44000 {Path.Combine(other, "src", "WebApi", "bin", "Debug", "net8.0", "EMSmartApi.WebApi")}");

        Assert.True(AspireStack.ContainsBackendAppProcess(listing, backend));
        Assert.False(AspireStack.ContainsBackendAppProcess(
            $"44000 {Path.Combine(other, "src", "WebApi", "bin", "Debug", "net8.0", "EMSmartApi.WebApi")}",
            backend));
    }

    [Fact]
    public void DetectsResourceStateAndFailureMarkersInAspireLog()
    {
        using var directory = new TemporaryDirectory();
        var log = directory.Write("aspire.log", string.Join('\n',
            "[e2-resource-state] api=Starting",
            "[e2-resource-state] worker-app=Running",
            "[e2-resource-failed] worker-app state=FailedToStart exitCode=1"));

        Assert.True(AspireStack.HasResourceState(log, "worker-app", "Running"));
        Assert.False(AspireStack.HasResourceState(log, "api", "Running"));
        Assert.Null(AspireStack.FindFailedResource(log, watchWorker: false));
        Assert.Equal("worker-app", AspireStack.FindFailedResource(log, watchWorker: true));

        var apiFailLog = directory.Write("aspire-api-fail.log", "[e2-resource-failed] api state=FailedToStart exitCode=1");
        Assert.Equal("api", AspireStack.FindFailedResource(apiFailLog, watchWorker: false));
    }
}
