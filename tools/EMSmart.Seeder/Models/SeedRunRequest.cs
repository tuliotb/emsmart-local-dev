using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.Models;

/// <summary>
/// Represents a complete seed run request, either from CLI or recipe merge.
/// </summary>
public sealed record SeedRunRequest(
    string Scenario,
    string? RecipePath,
    string Tenant,
    int FakerSeed,
    SeedRunMode Mode,
    IReadOnlyDictionary<string, object?> Parameters,
    string ConnectionString,
    bool TenantProvided = false,
    bool FakerSeedProvided = false,
    bool ModeProvided = false);