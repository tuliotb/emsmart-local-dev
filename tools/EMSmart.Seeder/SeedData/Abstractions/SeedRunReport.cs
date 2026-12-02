using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Detailed report produced after each seed run.
/// </summary>
public sealed record SeedRunReport
{
    /// <summary>Scenario name that was executed.</summary>
    public required string ScenarioName { get; init; }

    /// <summary>Recipe name or path, if loaded from a recipe.</summary>
    public string? RecipeName { get; init; }

    /// <summary>Run mode used.</summary>
    public required string Mode { get; init; }

    /// <summary>Faker seed used for deterministic generation.</summary>
    public required int FakerSeed { get; init; }

    /// <summary>Tenant identifier.</summary>
    public required string Tenant { get; init; }

    /// <summary>Target database host.</summary>
    public required string TargetDatabase { get; init; }

    /// <summary>Start timestamp (ISO 8601).</summary>
    public required DateTime StartedAt { get; init; }

    /// <summary>End timestamp (ISO 8601).</summary>
    public required DateTime? CompletedAt { get; init; }

    /// <summary>Duration in milliseconds.</summary>
    public long DurationMs { get; init; }

    /// <summary>Counts of registered entities for saved runs. For a dry run, counts only inserts attempted in the rolled-back transaction.</summary>
    public Dictionary<string, int> EntityCounts { get; init; } = new();

    /// <summary>Important generated IDs or natural keys useful for locating seeded data.</summary>
    public List<string> GeneratedKeys { get; init; } = new();

    /// <summary>Scenario metrics such as requested, created, and reused encounter counts.</summary>
    public Dictionary<string, int> Metrics { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True if the run succeeded.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>True when the scenario's database work was rolled back and was not committed.</summary>
    public bool RolledBack { get; init; }

    public bool DryRun { get; init; }

    public bool Persisted => Succeeded && !DryRun && !RolledBack;

    /// <summary>Number of encounters inserted by this run.</summary>
    public int Inserted { get; init; }
    /// <summary>Number of encounters reused by this run.</summary>
    public int Reused { get; init; }
    /// <summary>Rows inserted via EF Core, grouped by type.</summary>
    public Dictionary<string, int> Created { get; init; } = new();
    public SeededEntities Entities { get; init; } = new(null, null, null, []);
    public SeedError? Error { get; init; }

    /// <summary>Error message if the run failed.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Warning messages encountered during the run.</summary>
    public List<string> Warnings { get; init; } = new();
}