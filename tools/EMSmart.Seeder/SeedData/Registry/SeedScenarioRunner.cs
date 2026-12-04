using System.Data;
using System.Transactions;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

/// <summary>
/// Shared execution helper for SeedDataV2 scenarios.
/// </summary>
public sealed class SeedScenarioRunner
{
    private readonly SeedScenarioRegistry _registry;
    private readonly Func<string, ISeedScenario?> _scenarioResolver;

    public SeedScenarioRunner(SeedScenarioRegistry registry, Func<string, ISeedScenario?>? scenarioResolver = null)
    {
        _registry = registry;
        _scenarioResolver = scenarioResolver ?? registry.Get;
    }

    public async Task<SeedRunReport> RunAsync(string scenarioName, SeedRunContext context, CancellationToken cancellationToken = default, bool dryRun = false)
    {
        if (_registry.BuilderContext is not null && !ReferenceEquals(_registry.BuilderContext, context.BuilderContext))
        {
            throw new InvalidOperationException("SeedScenarioRunner requires the registry and run context to use the same BuilderContext.");
        }

        if (cancellationToken != context.BuilderContext.CancellationToken)
        {
            throw new InvalidOperationException("SeedScenarioRunner requires the supplied cancellation token to match the BuilderContext run token.");
        }

        var scenario = _scenarioResolver(scenarioName)
            ?? throw new ArgumentException($"Unknown scenario: {scenarioName}.", nameof(scenarioName));
        var descriptor = _registry.Describe(scenarioName)
            ?? new SeedScenarioDescriptor(scenario.Name, scenario.Description, scenario.Parameters, scenario.SupportedModes);

        if (!descriptor.SupportedModes.Contains(context.Mode.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Scenario '{scenarioName}' does not support mode '{context.Mode}'. Supported modes: {string.Join(", ", descriptor.SupportedModes)}");
        }
        if (context.Mode == SeedRunMode.ResetScenario && !context.AllowDestructiveOperations)
        {
            throw new InvalidOperationException("ResetScenario requires explicit destructive-operation approval from the caller.");
        }
        if (!SeedScenarioParameterValidator.TryValidate(descriptor, context.Parameters, out var normalizedParameters, out var validationError))
        {
            throw new ArgumentException(validationError, nameof(context));
        }
        context.ApplyNormalizedParameters(normalizedParameters);

        // BuilderContext may be reused by programmatic callers. Its entity cache and
        // metrics are run-scoped so a reset cannot observe entities deleted by an earlier run.
        context.BuilderContext.ClearCache();

        if (context.BuilderContext.DbContext is not DbContext dbContext)
        {
            throw new InvalidOperationException("SeedScenarioRunner requires an EF Core DbContext in order to provide atomic scenario execution.");
        }

        if (dbContext.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException(
                "SeedScenarioRunner requires a clean DbContext. Save or discard pending changes before starting a seed run.");
        }
        dbContext.ChangeTracker.Clear();

        if (dbContext.Database.CreateExecutionStrategy().RetriesOnFailure)
        {
            throw new InvalidOperationException(
                "Seed scenarios cannot run with a retry-enabled EF Core execution strategy because replaying a stateful scenario is unsafe. Disable retries for the seeder DbContext.");
        }

        if (dbContext.Database.CurrentTransaction is not null || Transaction.Current is not null)
        {
            throw new InvalidOperationException("SeedScenarioRunner requires ownership of its transaction. Commit or roll back the existing EF Core or ambient transaction before running a seed scenario.");
        }

        await ValidateTargetAsync(dbContext, cancellationToken);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        using var details = new SeedRunDetails(dbContext);
        details.Start();
        var countsAtEntry = context.BuilderContext.GetCreatedCounts();
        var keysAtEntry = context.BuilderContext.GetCreatedNaturalKeys().ToHashSet(StringComparer.Ordinal);
        var metricsAtEntry = context.BuilderContext.GetMetrics();
        var commitAttempted = false;
        var rollbackAttempted = false;
        try
        {
            using var runnerExecution = context.BeginRunnerExecution();
            var report = await scenario.RunAsync(context, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!report.Succeeded)
            {
                rollbackAttempted = true;
                try
                {
                    await RollbackAndResetAsync(transaction, dbContext, context);
                }
                catch (Exception rollbackException)
                {
                    var reportException = new InvalidOperationException(
                        $"Scenario '{report.ScenarioName}' returned a failed report: {report.ErrorMessage ?? "No error details were provided."}");
                    throw new AggregateException("The seed scenario reported failure and its rollback also failed.", reportException, rollbackException);
                }
                return MarkRolledBack(report) with { DryRun = dryRun };
            }

            var entities = await details.GetEntitiesAsync(context.BuilderContext, cancellationToken);
            report = MakeScenarioDelta(report, context, countsAtEntry, keysAtEntry, metricsAtEntry) with
            {
                Entities = entities,
                Created = details.Created,
                Inserted = entities.Encounters.Count(row => !row.Reused),
                Reused = entities.Encounters.Count(row => row.Reused),
                DryRun = dryRun
            };
            if (dryRun)
            {
                rollbackAttempted = true;
                await RollbackAndResetAsync(transaction, dbContext, context);
                return report with { RolledBack = true, EntityCounts = report.Created };
            }

            commitAttempted = true;
            try
            {
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch (Exception commitException)
            {
                throw new InvalidOperationException(
                    "The seed scenario commit failed and its outcome is ambiguous. The runner will not retry rollback or report the run as rolled back; verify database state before retrying.",
                    commitException);
            }
            return report;
        }
        catch (Exception originalException) when (!commitAttempted && !rollbackAttempted)
        {
            try
            {
                rollbackAttempted = true;
                await RollbackAndResetAsync(transaction, dbContext, context);
            }
            catch (Exception rollbackException)
            {
                throw new AggregateException("The seed scenario failed and its rollback also failed.", originalException, rollbackException);
            }
            throw;
        }
    }

    public async Task<IReadOnlyList<SeedRunReport>> RunDefaultBaselineAsync(SeedRunContext context, CancellationToken cancellationToken = default)
    {
        var reports = new List<SeedRunReport>();
        var basicReport = await RunAsync("basic", context, cancellationToken);
        reports.Add(basicReport);
        if (!basicReport.Succeeded)
        {
            return reports;
        }

        reports.Add(await RunAsync("realistic-population", context, cancellationToken));

        return reports;
    }

    private static SeedRunReport MarkRolledBack(SeedRunReport report) => report with
    {
        Succeeded = false,
        RolledBack = true,
        Error = report.Error ?? new SeedError("seed_failed", "run_scenario", null, null,
            report.ErrorMessage ?? "The scenario returned a failure.", null),
        Created = new Dictionary<string, int>(),
        Entities = new(null, null, null, []),
        Inserted = 0,
        Reused = 0,
        EntityCounts = new Dictionary<string, int>(),
        GeneratedKeys = new List<string>(),
        Metrics = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    };

    private static SeedRunReport MakeScenarioDelta(
        SeedRunReport report,
        SeedRunContext context,
        IReadOnlyDictionary<string, int> countsAtEntry,
        HashSet<string> keysAtEntry,
        IReadOnlyDictionary<string, int> metricsAtEntry)
    {
        var currentCounts = context.BuilderContext.GetCreatedCounts();
        var currentMetrics = context.BuilderContext.GetMetrics();
        return report with
        {
            EntityCounts = currentCounts
                .Select(pair => new KeyValuePair<string, int>(pair.Key, pair.Value - countsAtEntry.GetValueOrDefault(pair.Key)))
                .Where(pair => pair.Value > 0)
                .ToDictionary(),
            GeneratedKeys = context.BuilderContext.GetCreatedNaturalKeys().Where(key => !keysAtEntry.Contains(key)).ToList(),
            Metrics = currentMetrics
                .Select(pair => new KeyValuePair<string, int>(pair.Key, pair.Value - metricsAtEntry.GetValueOrDefault(pair.Key)))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static async Task ValidateTargetAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        if (dbContext.Database.GetDbConnection() is not NpgsqlConnection connection)
        {
            throw new InvalidOperationException("SeedScenarioRunner supports guarded PostgreSQL targets only.");
        }

        SeedTargetDatabaseGuard.ValidateStatic(connection.ConnectionString);
        var openedByGuard = connection.State != ConnectionState.Open;
        if (openedByGuard)
        {
            await connection.OpenAsync(cancellationToken);
        }
        try
        {
            await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection, cancellationToken);
        }
        finally
        {
            if (openedByGuard)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task RollbackAndResetAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, DbContext dbContext, SeedRunContext context)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        finally
        {
            dbContext.ChangeTracker.Clear();
            context.BuilderContext.ClearCache();
            context.ResetAfterRollback();
        }
    }
}