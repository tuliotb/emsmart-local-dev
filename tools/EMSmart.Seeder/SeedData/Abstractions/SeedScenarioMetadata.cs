using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Provides scenario metadata from the registry's single canonical definitions.
/// </summary>
internal static class SeedScenarioMetadata
{
    private static readonly Lazy<IReadOnlyDictionary<string, SeedScenarioDescriptor>> Descriptors = new(() =>
        new SeedScenarioRegistry()
            .List()
            .ToDictionary(descriptor => descriptor.Name, StringComparer.OrdinalIgnoreCase));

    public static SeedScenarioDescriptor Get(string name)
    {
        return Descriptors.Value.TryGetValue(name, out var descriptor)
            ? descriptor
            : throw new InvalidOperationException($"Scenario metadata is not registered for '{name}'.");
    }
}