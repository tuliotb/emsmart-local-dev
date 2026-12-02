namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Supported seed run modes for the EMSmart seed data system.
/// </summary>
public enum SeedRunMode
{
    /// <summary>
    /// Default. Finds existing scenario-owned data by deterministic keys and updates/reuses it.
    /// </summary>
    Upsert,

    /// <summary>
    /// Creates a new data set, using a unique run key to avoid collisions.
    /// </summary>
    Append,

    /// <summary>
    /// Deletes only data owned by the scenario/recipe, then reseeds.
    /// Requires explicit confirmation or --yes flag.
    /// </summary>
    ResetScenario
}