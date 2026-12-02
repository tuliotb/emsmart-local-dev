using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class WorkerDashboardCommands
{
    public static IResourceBuilder<ProjectResource> WithMessageEditor(
        this IResourceBuilder<ProjectResource> resource, string template)
    {
        var envelope = JsonNode.Parse(template)!.AsObject();
        var message = template;
        var body = new InteractionInput
        {
            Name = "body",
            Label = "JOB_MESSAGE body (JSON)",
            InputType = InputType.Text,
            Required = true,
            MaxLength = 65536,
            Value = envelope["Body"]!.GetValue<string>(),
            Description = "Edit the JSON object. The message type and envelope are kept automatically."
        };
        var commandLock = new SemaphoreSlim(1, 1);

        return resource.WithEnvironment(context => context.EnvironmentVariables["JOB_MESSAGE"] = message)
            .WithCommand("edit-and-run", "Edit and run", async context =>
            {
                if (!await commandLock.WaitAsync(0, context.CancellationToken))
                {
                    return CommandResults.Failure("A message run is already starting.");
                }
                try
                {
                    if (!CanStart(GetState(context)))
                    {
                        return CommandResults.Failure("Wait for this message run to finish before starting another.");
                    }

                    // Body is a JSON string inside the envelope, not an embedded JSON object.
                    using var document = JsonDocument.Parse(context.Arguments.GetString("body")!);
                    var editedBody = JsonSerializer.Serialize(document.RootElement);
                    var editedEnvelope = envelope.DeepClone().AsObject();
                    editedEnvelope["Body"] = editedBody;
                    message = editedEnvelope.ToJsonString();
                    body.Value = editedBody;
                    return await context.Services.GetRequiredService<ResourceCommandService>()
                        .ExecuteCommandAsync(context.ResourceName, KnownResourceCommands.StartCommand, context.CancellationToken);
                }
                finally
                {
                    commandLock.Release();
                }
            }, new CommandOptions
            {
                Description = "Edit this message's JSON body and run it once. Edits last for this AppHost session.",
                IconName = "Edit",
                IsHighlighted = true,
                Arguments = [body],
                ValidateArguments = context =>
                {
                    try
                    {
                        using var document = JsonDocument.Parse(context.Inputs.GetString("body")!);
                        if (document.RootElement.ValueKind != JsonValueKind.Object)
                        {
                            context.AddValidationError("body", "The message body must be a JSON object.");
                        }
                    }
                    catch (JsonException exception)
                    {
                        context.AddValidationError("body", "Invalid JSON: " + exception.Message);
                    }
                    return Task.CompletedTask;
                },
                UpdateState = context => CanStart(context.ResourceSnapshot.State?.Text)
                    ? ResourceCommandState.Enabled : ResourceCommandState.Disabled
            });
    }

    public static IResourceBuilder<ProjectResource> WithQueuePicker(
        this IResourceBuilder<ProjectResource> resource, IReadOnlyDictionary<string, string> queues, string initialQueue)
    {
        var selectedQueue = initialQueue;
        var input = new InteractionInput
        {
            Name = "queue",
            Label = "WorkerApp queue",
            InputType = InputType.Choice,
            Required = true,
            AllowCustomChoice = false,
            Options = queues.OrderBy(pair => pair.Key).Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Key)).ToList(),
            Value = selectedQueue,
            Description = "Queues configured for this worker. The API uses the same queue URLs."
        };
        var commandLock = new SemaphoreSlim(1, 1);

        return resource.WithEnvironment(context => context.EnvironmentVariables["QueueMessageTransport__queueId"] = selectedQueue)
            .WithCommand("select-queue", "Select queue and run", async context =>
            {
                if (!await commandLock.WaitAsync(0, context.CancellationToken))
                {
                    return CommandResults.Failure("A queue change is already in progress.");
                }
                try
                {
                    var state = GetState(context);
                    if (!CanStart(state) && state != KnownResourceStates.Running)
                    {
                        return CommandResults.Failure("Wait for the worker to finish starting or stopping.");
                    }
                    selectedQueue = context.Arguments.GetString("queue")!;
                    input.Value = selectedQueue;
                    context.Logger.LogInformation("WorkerApp queue: {QueueId} ({QueueUrl})", selectedQueue, queues[selectedQueue]);
                    return await context.Services.GetRequiredService<ResourceCommandService>()
                        .ExecuteCommandAsync(context.ResourceName,
                            state == KnownResourceStates.Running ? KnownResourceCommands.RestartCommand : KnownResourceCommands.StartCommand,
                            context.CancellationToken);
                }
                finally
                {
                    commandLock.Release();
                }
            }, new CommandOptions
            {
                Description = "Select a queue, then start or restart WorkerApp to consume it. The selection lasts for this AppHost session.",
                IconName = "Options",
                Arguments = [input],
                UpdateState = context => CanStart(context.ResourceSnapshot.State?.Text) || context.ResourceSnapshot.State?.Text == KnownResourceStates.Running
                    ? ResourceCommandState.Enabled : ResourceCommandState.Disabled
            });
    }

    private static string? GetState(ExecuteCommandContext context) =>
        context.Services.GetRequiredService<ResourceNotificationService>().TryGetCurrentState(context.ResourceName, out var state)
            ? state.Snapshot.State?.Text : null;

    private static bool CanStart(string? state) => state == KnownResourceStates.NotStarted
        || state == KnownResourceStates.Exited || state == KnownResourceStates.Finished || state == KnownResourceStates.FailedToStart;
}
