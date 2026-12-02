using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal sealed class DatabaseRebuildResource(string name) : Resource(name);

internal static class DatabaseDashboardCommands
{
    private static readonly string[] StoppedStates =
    [
        KnownResourceStates.Exited,
        KnownResourceStates.Finished,
        KnownResourceStates.NotStarted,
        KnownResourceStates.FailedToStart
    ];

    private static readonly string[] TerminalStates =
    [
        KnownResourceStates.Exited,
        KnownResourceStates.Finished,
        KnownResourceStates.FailedToStart
    ];

    public static IResourceBuilder<DatabaseRebuildResource> WithDatabaseRebuild(
        this IResourceBuilder<DatabaseRebuildResource> resource,
        IResourceBuilder<ProjectResource> rebuild,
        params IResourceBuilder<ProjectResource>[] applications)
    {
        var commandLock = new SemaphoreSlim(1, 1);

        return resource.WithCommand(KnownResourceCommands.StartCommand, "Start", async context =>
        {
            if (!await commandLock.WaitAsync(0, context.CancellationToken))
            {
                return CommandResults.Failure("A database rebuild is already in progress.");
            }

            var notifications = context.Services.GetRequiredService<ResourceNotificationService>();
            var logger = context.Services.GetRequiredService<ResourceLoggerService>().GetLogger(resource.Resource);
            async Task<ExecuteCommandResult> CompleteAsync(ExecuteCommandResult result)
            {
                await notifications.PublishUpdateAsync(resource.Resource, snapshot => snapshot with
                {
                    State = result.Success ? KnownResourceStates.Finished : KnownResourceStates.Exited,
                    ExitCode = result.Success ? 0 : 1
                });
                return result;
            }

            try
            {
                await notifications.PublishUpdateAsync(resource.Resource, snapshot => snapshot with
                {
                    State = KnownResourceStates.Running,
                    ExitCode = null
                });
                var commands = context.Services.GetRequiredService<ResourceCommandService>();
                var running = applications.Where(application =>
                    notifications.TryGetCurrentState(application.Resource.Name, out var state)
                    && state.Snapshot.State?.Text == KnownResourceStates.Running).ToArray();

                logger.LogInformation("Stopping database-backed applications: {Applications}",
                    running.Length == 0 ? "none" : string.Join(", ", running.Select(application => application.Resource.Name)));
                foreach (var application in running)
                {
                    var result = await commands.ExecuteCommandAsync(
                        application.Resource, KnownResourceCommands.StopCommand, context.CancellationToken);
                    if (!result.Success)
                    {
                        return await CompleteAsync(Failure("stop", application.Resource.Name, result));
                    }
                }

                await Task.WhenAll(running.Select(application => notifications.WaitForResourceAsync(
                    application.Resource.Name, StoppedStates, context.CancellationToken)));

                logger.LogInformation("Starting Seeder database rebuild.");
                var rebuildStart = await commands.ExecuteCommandAsync(
                    rebuild.Resource, KnownResourceCommands.StartCommand, context.CancellationToken);
                if (!rebuildStart.Success)
                {
                    return await CompleteAsync(Failure("start", rebuild.Resource.Name, rebuildStart));
                }

                var completed = await notifications.WaitForResourceAsync(rebuild.Resource.Name,
                    resourceEvent => TerminalStates.Contains(resourceEvent.Snapshot.State?.Text),
                    context.CancellationToken);
                if (completed.Snapshot.ExitCode != 0)
                {
                    logger.LogError("Seeder database rebuild failed with exit code {ExitCode}.", completed.Snapshot.ExitCode);
                    return await CompleteAsync(CommandResults.Failure(
                        $"Seeder rebuild failed with exit code {completed.Snapshot.ExitCode}. Applications remain stopped."));
                }

                logger.LogInformation("Database rebuild completed. Restarting: {Applications}",
                    running.Length == 0 ? "none" : string.Join(", ", running.Select(application => application.Resource.Name)));
                foreach (var application in running)
                {
                    var result = await commands.ExecuteCommandAsync(
                        application.Resource, KnownResourceCommands.StartCommand, context.CancellationToken);
                    if (!result.Success)
                    {
                        return await CompleteAsync(Failure("restart", application.Resource.Name, result));
                    }
                }

                await Task.WhenAll(running.Select(application => notifications.WaitForResourceHealthyAsync(
                    application.Resource.Name, WaitBehavior.StopOnResourceUnavailable, context.CancellationToken)));

                logger.LogInformation("Database rebuild complete. Previously running applications are healthy.");
                return await CompleteAsync(CommandResults.Success("Database rebuilt and previously running applications restarted."));
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Database rebuild canceled. Applications remain stopped.");
                return await CompleteAsync(CommandResults.Canceled());
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Database rebuild orchestration failed. Applications remain stopped.");
                return await CompleteAsync(CommandResults.Failure(exception));
            }
            finally
            {
                commandLock.Release();
            }
        }, new CommandOptions
        {
            Description = "Stop database-backed applications, rebuild the local database, then restart the applications that were running.",
            ConfirmationMessage = "Rebuild the local database? Database-backed applications will be stopped while it runs.",
            IconName = "Play",
            IsHighlighted = true,
            Progress = new CommandProgressOptions
            {
                Title = "Rebuilding local database",
                Message = "Stopping applications, rebuilding the database, and restoring application health."
            }
        });
    }

    private static ExecuteCommandResult Failure(string action, string resource, ExecuteCommandResult result) =>
        CommandResults.Failure($"Could not {action} {resource}: {result.Message ?? "unknown error"}");
}
