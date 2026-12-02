using EMSmart.Seeder.Model;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Applies the common scenario lifecycle while leaving transaction ownership to <c>SeedScenarioRunner</c>.
/// </summary>
public static class SeedScenarioExecution
{
    public static async Task<SeedRunReport> RunAsync(
        string scenarioName,
        SeedRunContext context,
        Func<Task> executeAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scenarioName);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(executeAsync);

        if (!context.IsRunnerExecutionActive
            || context.BuilderContext.DbContext is not DbContext dbContext
            || dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Seed scenarios must be executed through SeedScenarioRunner so database safety and transaction guarantees are enforced.");
        }

        var startedAt = DateTime.UtcNow;
        try
        {
            await executeAsync();
            return CreateReport(scenarioName, context, startedAt, succeeded: true, errorMessage: null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CreateReport(scenarioName, context, startedAt, succeeded: false, errorMessage: exception.Message) with
            {
                Error = SeedError.FromException(exception, "run_scenario")
            };
        }
    }

    private static SeedRunReport CreateReport(
        string scenarioName,
        SeedRunContext context,
        DateTime startedAt,
        bool succeeded,
        string? errorMessage)
    {
        var completedAt = DateTime.UtcNow;
        return new SeedRunReport
        {
            ScenarioName = scenarioName,
            Mode = context.Mode.ToString(),
            FakerSeed = context.FakerSeed,
            Tenant = context.Tenant,
            TargetDatabase = "local",
            StartedAt = startedAt,
            CompletedAt = completedAt,
            DurationMs = (long)(completedAt - startedAt).TotalMilliseconds,
            EntityCounts = context.BuilderContext.GetCreatedCounts(),
            GeneratedKeys = context.BuilderContext.GetCreatedNaturalKeys(),
            Metrics = context.BuilderContext.GetMetrics(),
            Warnings = context.Warnings.ToList(),
            Succeeded = succeeded,
            ErrorMessage = errorMessage
        };
    }
}