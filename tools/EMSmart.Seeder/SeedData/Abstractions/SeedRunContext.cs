using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Wraps BuilderContext + faker seed + tenant + run mode + run key for a seed run.
/// Provides the deterministic environment for scenario execution.
/// </summary>
public sealed class SeedRunContext
{
    /// <summary>The underlying BuilderContext used by existing SeedDataV2 builders/scenarios.</summary>
    public BuilderContext BuilderContext { get; }

    /// <summary>Faker seed value for deterministic data generation.</summary>
    public int FakerSeed { get; }

    /// <summary>Target tenant name.</summary>
    public string Tenant { get; }

    /// <summary>Run mode.</summary>
    public SeedRunMode Mode { get; }

    /// <summary>Unique identifier for this run (useful in Append mode).</summary>
    public string RunKey { get; }

    /// <summary>Parameters passed for this run.</summary>
    public IReadOnlyDictionary<string, object?> Parameters { get; private set; }

    /// <summary>Explicit approval for scenario-owned destructive cleanup.</summary>
    public bool AllowDestructiveOperations { get; }

    internal bool IsRunnerExecutionActive { get; private set; }

    /// <summary>Warnings produced by shared setup helpers during the run.</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>True after a curated reference-data profile was imported for this run.</summary>
    public bool HasReferenceData { get; private set; }

    public void MarkReferenceDataImported()
    {
        HasReferenceData = true;
    }

    /// <summary>Resets mutable per-scenario state after its transaction is rolled back.</summary>
    public void ResetAfterRollback()
    {
        Warnings.Clear();
        HasReferenceData = false;
    }

    public SeedRunContext(
        BuilderContext builderContext,
        int fakerSeed,
        string tenant,
        SeedRunMode mode,
        string runKey,
        IReadOnlyDictionary<string, object?> parameters,
        bool allowDestructiveOperations = false)
    {
        BuilderContext = builderContext;
        FakerSeed = fakerSeed;
        Tenant = tenant;
        Mode = mode;
        RunKey = runKey;
        Parameters = parameters;
        AllowDestructiveOperations = allowDestructiveOperations;
    }

    internal void ApplyNormalizedParameters(IReadOnlyDictionary<string, object?> parameters)
    {
        Parameters = parameters;
    }

    internal IDisposable BeginRunnerExecution()
    {
        if (IsRunnerExecutionActive)
        {
            throw new InvalidOperationException("This seed run context is already executing through a runner.");
        }

        IsRunnerExecutionActive = true;
        return new RunnerExecutionScope(this);
    }

    private sealed class RunnerExecutionScope : IDisposable
    {
        private SeedRunContext? _context;

        public RunnerExecutionScope(SeedRunContext context) => _context = context;

        public void Dispose()
        {
            var context = Interlocked.Exchange(ref _context, null);
            if (context is not null)
            {
                context.IsRunnerExecutionActive = false;
            }
        }
    }
}