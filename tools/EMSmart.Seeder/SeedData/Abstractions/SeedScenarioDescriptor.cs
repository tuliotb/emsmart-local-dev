namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Describes a registered scenario and its capabilities.
/// </summary>
public sealed record SeedScenarioDescriptor(
    string Name,
    string Description,
    IReadOnlyList<SeedParameterDefinition> Parameters,
    IReadOnlyList<string> SupportedModes);