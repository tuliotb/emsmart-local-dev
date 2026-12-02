namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Describes a single parameter accepted by a scenario.
/// </summary>
public sealed record SeedParameterDefinition(
    string Name,
    string Type,
    object? DefaultValue,
    string Description,
    bool Required);