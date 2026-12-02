using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmart.Seeder.Model;

public abstract class ModelSeedScenario(BuilderContext context) : ISeedScenario
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    protected abstract string SeedIdentityPrefix { get; }

    public virtual IReadOnlyList<SeedParameterDefinition> Parameters => [];
    public virtual IReadOnlyList<string> SupportedModes => [nameof(SeedRunMode.Upsert), nameof(SeedRunMode.Append), nameof(SeedRunMode.ResetScenario)];
    public bool CanCleanup => true;
    protected BuilderContext Context { get; } = context;
    protected ModelGraphEngine Engine { get; } = new(context);
    protected DateTime Now => Context.Now;
    protected virtual string? IdentitySeparator => null;

    public Task<SeedRunReport> RunAsync(SeedRunContext context, CancellationToken cancellationToken = default) =>
        SeedScenarioExecution.RunAsync(Name, context, async () =>
        {
            if (!ReferenceEquals(Context, context.BuilderContext))
            {
                throw new InvalidOperationException("The model scenario and run must share a BuilderContext.");
            }

            await PrepareAsync(context, cancellationToken);
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await CleanupAsync(context, cancellationToken);
            }
            await BasicDataHelper.EnsureAsync(context, cancellationToken);
            await SeedAsync(context, cancellationToken);
        });

    public virtual Task CleanupAsync(SeedRunContext context, CancellationToken cancellationToken = default)
    {
        if (!context.IsRunnerExecutionActive || !context.AllowDestructiveOperations)
        {
            throw new InvalidOperationException("Scenario cleanup requires an approved runner transaction.");
        }

        return ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(
            Context, SeedIdentityPrefix, cancellationToken, identitySeparator: IdentitySeparator);
    }

    protected virtual Task PrepareAsync(SeedRunContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    protected abstract Task SeedAsync(SeedRunContext context, CancellationToken cancellationToken);
}
