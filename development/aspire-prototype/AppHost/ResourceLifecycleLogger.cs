using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Hosting;

internal sealed class ResourceLifecycleLogger(
    ResourceNotificationService notifications,
    ResourceLoggerService resourceLogs) : BackgroundService
{
    private static readonly HashSet<string> _watchedResources = new(
        ["api", "worker-app", "billing-rules-worker", "audit-inbox"],
        StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastState = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await foreach (var change in notifications.WatchAsync(stoppingToken))
            {
                var name = change.Resource.Name;
                if (!_watchedResources.Contains(name))
                {
                    continue;
                }

                var state = change.Snapshot.State?.Text;
                if (string.IsNullOrWhiteSpace(state) ||
                    (lastState.TryGetValue(name, out var previous) && string.Equals(previous, state, StringComparison.Ordinal)))
                {
                    continue;
                }

                lastState[name] = state;
                Console.WriteLine($"[e2-resource-state] {name}={state}");

                if (state == KnownResourceStates.FailedToStart || state == KnownResourceStates.Exited)
                {
                    var exitCode = change.Snapshot.ExitCode?.ToString() ?? "unknown";
                    Console.Error.WriteLine($"[e2-resource-failed] {name} state={state} exitCode={exitCode}");
                    await DumpRecentLogsAsync(change.ResourceId, name, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task DumpRecentLogsAsync(string resourceId, string name, CancellationToken stoppingToken)
    {
        try
        {
            var tail = new Queue<string>(30);
            await foreach (var batch in resourceLogs.GetAllAsync(resourceId).WithCancellation(stoppingToken))
            {
                foreach (var line in batch)
                {
                    if (tail.Count == 30)
                    {
                        tail.Dequeue();
                    }
                    tail.Enqueue(line.Content);
                }
            }

            foreach (var line in tail)
            {
                Console.Error.WriteLine($"[{name}] {line}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"[{name}] Could not read resource logs: {ex.Message}");
        }
    }
}
