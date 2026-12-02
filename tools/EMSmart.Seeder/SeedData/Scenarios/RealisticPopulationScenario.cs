using System.Security.Cryptography;
using System.Text;
using EMSmartApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Seeds a realistic population of encounters with diverse clinical scenarios.
/// Uses the EncounterOrchestrator for high-level encounter generation with
/// all dependencies automatically resolved.
/// </summary>
/// <remarks>
/// This scenario is ideal for:
/// <list type="bullet">
///   <item><description>Local development database seeding</description></item>
///   <item><description>Integration testing with realistic data</description></item>
///   <item><description>Demo environments</description></item>
///   <item><description>Performance testing with varied encounter types</description></item>
/// </list>
///
/// The scenario first ensures lookup/reference data exists, then uses the orchestrator
/// to create a configurable number of encounters with a realistic distribution of
/// clinical profiles. When a reference-data profile is requested, imported payors,
/// diagnoses, charges, and tracks are preferred over synthetic builder fallbacks.
///
/// Usage:
/// <code>
/// var scenario = new RealisticPopulationScenario(context, count: 100);
/// await scenario.Execute();
/// </code>
/// </remarks>
public class RealisticPopulationScenario : ScenarioBase, ISeedScenario
{
    private int _encounterCount;
    private EncounterMixStrategy _mixStrategy;
    private string? _runKey;
    private bool _basicDataEnsured;
    private bool _useReferenceData;
    private bool _geographicDistribution;

    /// <summary>
    /// Creates a new realistic population scenario.
    /// </summary>
    /// <param name="context">The builder context.</param>
    /// <param name="encounterCount">Number of encounters to create. Default is 50.</param>
    /// <param name="mixStrategy">The distribution strategy for encounter types. Default is Realistic.</param>
    public RealisticPopulationScenario(
        BuilderContext context,
        int encounterCount = 50,
        EncounterMixStrategy mixStrategy = EncounterMixStrategy.Realistic)
        : base(context)
    {
        _encounterCount = encounterCount;
        _mixStrategy = mixStrategy;
    }

    protected override string ScenarioName => $"Realistic Population ({_encounterCount} encounters)";

    public RealisticPopulationScenario WithCount(int count)
    {
        _encounterCount = Math.Max(1, count);
        return this;
    }

    public RealisticPopulationScenario WithMixStrategy(EncounterMixStrategy mixStrategy)
    {
        _mixStrategy = mixStrategy;
        return this;
    }

    public RealisticPopulationScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    public RealisticPopulationScenario WithReferenceData(bool useReferenceData, bool geographicDistribution)
    {
        _useReferenceData = useReferenceData;
        _geographicDistribution = geographicDistribution;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        if (!_basicDataEnsured)
        {
            Console.WriteLine("  → Ensuring basic data exists...");
            if (_useReferenceData)
            {
                var directRunContext = new SeedRunContext(
                    _context,
                    fakerSeed: _context.Seed ?? 0,
                    tenant: "EMS|MC",
                    mode: SeedRunMode.Upsert,
                    runKey: _runKey ?? (_context.Seed ?? 0).ToString(),
                    parameters: new Dictionary<string, object?>
                    {
                        [ReferenceDataProfileLoader.ReferenceDataProfileParameter] = ReferenceDataProfileLoader.DefaultProfileName
                    });
                await BasicDataHelper.EnsureAsync(directRunContext);
            }
            else
            {
                await new BasicDataScenario(_context).Execute();
            }

            _basicDataEnsured = true;
        }

        var orchestrator = new EncounterOrchestrator(
            _context,
            useReferenceData: _useReferenceData,
            geographicDistribution: _geographicDistribution);

        Console.WriteLine($"  → Generating {_encounterCount} encounters with {_mixStrategy} strategy...");
        var encounterPrefix = _runKey is null ? null : $"SEED-RP-{_runKey}";
        var encounters = await orchestrator.CreateEncounterSet(
            _encounterCount,
            _mixStrategy,
            encounterNumberPrefix: encounterPrefix,
            upsertByEncounterNumber: encounterPrefix is not null);

        // A generic facility leaves encounter address fields editable for manual testing.
        if (!await _context.DbContext.Locations.AnyAsync(x => x.Name == "Seeder - Generic Facility", _context.CancellationToken))
        {
            var locationTypeId = await _context.DbContext.LocationTypes
                .OrderBy(x => x.Id).Select(x => x.Id).FirstAsync(_context.CancellationToken);
            _context.DbContext.Locations.Add(new Location
            {
                Name = "Seeder - Generic Facility",
                LocationTypeId = locationTypeId,
                IsGenericFacility = true,
                IsEnabled = true
            });
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
        }

        PrintSummary(encounters);
    }

    private void PrintSummary(List<Domain.Entities.Encounter> encounters)
    {
        var byStatus = encounters.GroupBy(e => e.Status).ToList();
        var byLos = encounters.GroupBy(e => e.LevelOfService?.Name ?? "Unknown").ToList();
        var byResponseType = encounters.GroupBy(e => e.ResponseType?.Name ?? "Unknown").ToList();

        Console.WriteLine();
        Console.WriteLine("  📊 Encounter Summary:");
        Console.WriteLine($"     Total: {encounters.Count}");

        Console.WriteLine("     By Status:");
        foreach (var group in byStatus.OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"       - {group.Key}: {group.Count()}");
        }

        Console.WriteLine("     By Level of Service:");
        foreach (var group in byLos.OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"       - {group.Key}: {group.Count()}");
        }

        Console.WriteLine("     By Response Type:");
        foreach (var group in byResponseType.OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"       - {group.Key}: {group.Count()}");
        }
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("realistic-population");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("realistic-population", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-RP-", cancellationToken);
            }

            await BasicDataHelper.EnsureAsync(context, cancellationToken);
            _basicDataEnsured = true;

            var encounterCount = GetInt(context, "encounterCount", 50);
            var mixStrategy = GetEnum(context, "mixStrategy", EncounterMixStrategy.Realistic);
            var geographicDistribution = GetBool(context, "geographicDistribution", context.HasReferenceData);
            var runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : BuildDeterministicIdentity(context, encounterCount, mixStrategy, geographicDistribution);

            WithRunKey(runKey);
            WithCount(encounterCount);
            WithMixStrategy(mixStrategy);
            WithReferenceData(context.HasReferenceData, geographicDistribution);

            await Execute();

        });
    }

    async Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-RP-", cancellationToken);
    }

    private static string BuildDeterministicIdentity(
        SeedRunContext context,
        int encounterCount,
        EncounterMixStrategy mixStrategy,
        bool geographicDistribution)
    {
        var profile = ReferenceDataProfileLoader.TryGetRequestedProfile(context.Parameters, out var requestedProfile)
            ? requestedProfile.Trim().ToLowerInvariant()
            : "none";
        var canonicalIdentity = string.Join('|', new[]
        {
            "realistic-population-v1",
            $"tenant={context.Tenant.Trim().ToLowerInvariant()}",
            $"seed={context.FakerSeed}",
            $"count={encounterCount}",
            $"mix={mixStrategy.ToString().ToLowerInvariant()}",
            $"geographic={geographicDistribution.ToString().ToLowerInvariant()}",
            $"reference-profile={profile}"
        });
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalIdentity));
        return $"v1-{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    private static int GetInt(SeedRunContext context, string key, int defaultValue)
    {
        if (!context.Parameters.TryGetValue(key, out var value) || value is null)
        {
            return defaultValue;
        }

        if (value is int intValue)
        {
            return intValue;
        }

        return int.TryParse(value.ToString(), out var parsed) ? parsed : defaultValue;
    }

    private static bool GetBool(SeedRunContext context, string key, bool defaultValue)
    {
        if (!context.Parameters.TryGetValue(key, out var value) || value is null)
        {
            return defaultValue;
        }

        if (value is bool boolValue)
        {
            return boolValue;
        }

        return bool.TryParse(value.ToString(), out var parsed) ? parsed : defaultValue;
    }

    private static TEnum GetEnum<TEnum>(SeedRunContext context, string key, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        if (!context.Parameters.TryGetValue(key, out var value) || value is null)
        {
            return defaultValue;
        }

        return Enum.TryParse<TEnum>(value.ToString(), ignoreCase: true, out var parsed)
            ? parsed
            : defaultValue;
    }
}

/// <summary>
/// Seeds encounters focused on a specific clinical scenario for targeted testing.
/// </summary>
public class FocusedTestScenario : ScenarioBase
{
    private readonly int _encounterCount;
    private readonly EncounterProfile _profile;

    /// <summary>
    /// Creates a focused test scenario for a specific clinical profile.
    /// </summary>
    /// <param name="context">The builder context.</param>
    /// <param name="profile">The specific clinical profile to focus on.</param>
    /// <param name="encounterCount">Number of encounters to create.</param>
    public FocusedTestScenario(
        BuilderContext context,
        EncounterProfile profile,
        int encounterCount = 10)
        : base(context)
    {
        _profile = profile;
        _encounterCount = encounterCount;
    }

    protected override string ScenarioName => $"Focused Test ({_profile}, {_encounterCount} encounters)";

    protected override async Task ExecuteCore()
    {
        // Ensure basic data exists
        await new BasicDataScenario(_context).Execute();

        // Create orchestrator and generate test encounters
        var orchestrator = new EncounterOrchestrator(_context);
        var encounters = await orchestrator.CreateTestEncounters(_encounterCount, _profile);

        Console.WriteLine($"  ✓ Created {encounters.Count} {_profile} encounters for testing");
    }
}

/// <summary>
/// Seeds a small set of encounters for quick development testing.
/// </summary>
public class QuickDevScenario : ScenarioBase
{
    public QuickDevScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => "Quick Dev Setup";

    protected override async Task ExecuteCore()
    {
        // Minimal basic data
        await new BasicDataScenario(_context).Execute();

        // Create just a few encounters of each type for dev testing
        var orchestrator = new EncounterOrchestrator(_context);

        Console.WriteLine("  → Creating sample encounters for each profile...");

        foreach (var profile in Enum.GetValues<EncounterProfile>())
        {
            var encounter = await orchestrator.CreateRealisticEncounter(profile);
            Console.WriteLine($"    ✓ Created {profile} encounter (ID: {encounter.Id})");
        }

        Console.WriteLine($"  ✓ Created {Enum.GetValues<EncounterProfile>().Length} sample encounters");
    }
}
