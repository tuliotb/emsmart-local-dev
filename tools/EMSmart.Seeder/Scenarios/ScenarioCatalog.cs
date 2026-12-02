using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

namespace EMSmart.Seeder.Scenarios;

/// <summary>
/// Thin CLI/UI wrapper around the shared SeedDataV2 scenario registry.
/// </summary>
internal sealed class ScenarioCatalog
{
    private readonly BuilderContext? _builderContext;

    public ScenarioCatalog()
    {
    }

    public ScenarioCatalog(BuilderContext builderContext)
    {
        _builderContext = builderContext;
    }

    public IReadOnlyList<SeedScenarioDescriptor> List()
    {
        return CreateRegistry().List();
    }

    public SeedScenarioDescriptor? Describe(string name)
    {
        return CreateRegistry().Describe(name);
    }

    public ISeedScenario? Get(string name)
    {
        return _builderContext is null ? null : CreateRegistry().Get(name);
    }

    public bool Contains(string name) => CreateRegistry().Contains(name);

    private SeedScenarioRegistry CreateRegistry()
    {
        return new SeedScenarioRegistry(_builderContext);
    }
}