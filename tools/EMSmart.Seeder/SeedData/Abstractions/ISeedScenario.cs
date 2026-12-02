namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Interface for a seed scenario that can be described and executed.
/// Scenarios declare their own metadata (name, description, parameters, supported modes)
/// and implement RunAsync/CleanupAsync for execution lifecycle.
/// </summary>
public interface ISeedScenario
{
    /// <summary>The stable scenario name used in CLI --scenario and recipe references.</summary>
    string Name { get; }

    /// <summary>Human-readable description of what this scenario creates.</summary>
    string Description { get; }

    /// <summary>Configurable parameters accepted by this scenario.</summary>
    IReadOnlyList<SeedParameterDefinition> Parameters { get; }

    /// <summary>Run modes this scenario supports: "Upsert", "Append", "ResetScenario".</summary>
    IReadOnlyList<string> SupportedModes { get; }

    /// <summary>True if the scenario owns its data and can clean it up via CleanupAsync.</summary>
    bool CanCleanup { get; }

    /// <summary>
    /// Executes the scenario with the given context.
    /// The scenario must dispatch based on SeedRunContext.Mode:
    ///   Upsert: create or update by deterministic keys
    ///   Append: always create new data with unique run key
    ///   ResetScenario: cleanup owned data, then reseed
    /// </summary>
    Task<SeedRunReport> RunAsync(SeedRunContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes only data owned by this scenario (identified by encounter number prefix, etc.).
    /// Should throw NotSupportedException if CanCleanup is false.
    /// </summary>
    Task CleanupAsync(SeedRunContext context, CancellationToken cancellationToken = default);
}