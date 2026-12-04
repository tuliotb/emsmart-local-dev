using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

/// <summary>
/// Shared catalog of SeedDataV2 scenarios, metadata, aliases, and scenario construction.
/// </summary>
public sealed class SeedScenarioRegistry
{
    private static readonly SeedParameterDefinition[] ReferenceDataParameters =
    {
        new(ReferenceDataProfileLoader.ReferenceDataProfileParameter, "string", "none", "Optional curated reference data profile to import before scenario data (for example: local-default).", false),
        new(ReferenceDataProfileLoader.UseReferenceDataParameter, "bool", false, "Shortcut for referenceDataProfile=local-default.", false),
        new("geographicDistribution", "bool", false, "When supported, distribute synthetic patients across curated state residence profiles.", false)
    };

    private readonly BuilderContext? _builderContext;
    private readonly Dictionary<string, ScenarioRegistration> _scenarios = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);

    public SeedScenarioRegistry(BuilderContext? builderContext = null)
    {
        _builderContext = builderContext;

        Register(
            "basic",
            "Basic reference data (payors, diagnoses, charges, tracks, steps, etc.; does not seed providers or patients).",
            Array.Empty<SeedParameterDefinition>(),
            new[] { "Upsert", "Append" },
            ctx => new BasicDataScenario(ctx));

        Register(
            "realistic-population",
            "Realistic local population with clinically coherent patients, payors, diagnoses, charges, and workflow tracks.",
            new[]
            {
                new SeedParameterDefinition("encounterCount", "int", 50, "Number of realistic encounters to create.", false),
                new SeedParameterDefinition("mixStrategy", "string", "Realistic", "Encounter mix strategy: Realistic, AllRoutine, AllEmergency, Diverse, CardiacFocus, TraumaFocus.", false),
                new SeedParameterDefinition("geographicDistribution", "bool", null, "Distribute synthetic patients across curated state residence profiles. Defaults to true when referenceDataProfile is set.", false)
            },
            new[] { "Upsert", "Append", "ResetScenario" },
            ctx => new RealisticPopulationScenario(ctx));
    }

    public IReadOnlyList<SeedScenarioDescriptor> List()
    {
        return _scenarios.Keys
            .Concat(_aliases.Keys)
            .Select(Describe)
            .OfType<SeedScenarioDescriptor>()
            .OrderBy(s => s.Name)
            .ToList();
    }

    public SeedScenarioDescriptor? Describe(string name)
    {
        var registration = GetRegistration(name);
        return registration is null
            ? null
            : new SeedScenarioDescriptor(name, registration.Description, registration.Parameters, registration.SupportedModes);
    }

    public ISeedScenario? Get(string name)
    {
        var registration = GetRegistration(name);
        if (registration is null)
        {
            return null;
        }

        if (_builderContext is null)
        {
            throw new InvalidOperationException("A BuilderContext is required to construct seed scenarios.");
        }

        return registration.Factory(_builderContext);
    }

    public bool Contains(string name) => GetRegistration(name) is not null;

    internal BuilderContext? BuilderContext => _builderContext;

    private void Register(
        string name,
        string description,
        IReadOnlyList<SeedParameterDefinition> parameters,
        IReadOnlyList<string> supportedModes,
        Func<BuilderContext, ISeedScenario> factory)
    {
        _scenarios[name] = new ScenarioRegistration(description, AppendReferenceDataParameters(parameters), supportedModes, factory);
    }

    private static IReadOnlyList<SeedParameterDefinition> AppendReferenceDataParameters(IReadOnlyList<SeedParameterDefinition> parameters)
    {
        return parameters
            .Concat(ReferenceDataParameters.Where(common => parameters.All(p => !p.Name.Equals(common.Name, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }

    private void Alias(string alias, string target)
    {
        _aliases[alias] = target;
    }

    private ScenarioRegistration? GetRegistration(string name)
    {
        if (_scenarios.TryGetValue(name, out var registration))
        {
            return registration;
        }

        return _aliases.TryGetValue(name, out var target) && _scenarios.TryGetValue(target, out registration)
            ? registration
            : null;
    }

    private sealed record ScenarioRegistration(
        string Description,
        IReadOnlyList<SeedParameterDefinition> Parameters,
        IReadOnlyList<string> SupportedModes,
        Func<BuilderContext, ISeedScenario> Factory);

}