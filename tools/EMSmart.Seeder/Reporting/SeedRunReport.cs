using EMSmart.Seeder.Model;

namespace EMSmart.Seeder.Reporting;

public enum SeedRunMode
{
    /// <summary>Reuses rows the spec already owns; creates the missing ones.</summary>
    Upsert,
    /// <summary>Creates a fresh copy with a unique run suffix on every encounter identity.</summary>
    Append,
    /// <summary>Deletes the rows the spec owns, then seeds them again. Requires --yes or confirmation.</summary>
    ResetScenario
}

/// <summary>The result of one run. <c>e2 seed --json</c> and agents read this shape.</summary>
public sealed record SeedRunReport
{
    public required string ScenarioName { get; init; }
    public required string Mode { get; init; }
    public required int FakerSeed { get; init; }
    public string Tenant { get; init; } = "EMS|MC";
    public required string TargetDatabase { get; init; }
    public required DateTime StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public long DurationMs { get; init; }
    /// <summary>Rows registered by a saved run. For a dry run, the inserts attempted before rollback.</summary>
    public Dictionary<string, int> EntityCounts { get; init; } = new();
    public List<string> GeneratedKeys { get; init; } = new();
    public Dictionary<string, int> Metrics { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public required bool Succeeded { get; init; }
    public bool RolledBack { get; init; }
    public bool DryRun { get; init; }
    public bool Persisted => Succeeded && !DryRun && !RolledBack;
    /// <summary>Encounters inserted by this run.</summary>
    public int Inserted { get; init; }
    /// <summary>Encounters reused by this run.</summary>
    public int Reused { get; init; }
    /// <summary>Rows inserted, grouped by entity type.</summary>
    public Dictionary<string, int> Created { get; init; } = new();
    public SeededEntities Entities { get; init; } = new(null, null, null, []);
    public SeedError? Error { get; init; }
    public string? ErrorMessage { get; init; }
    public List<string> Warnings { get; init; } = new();
}
