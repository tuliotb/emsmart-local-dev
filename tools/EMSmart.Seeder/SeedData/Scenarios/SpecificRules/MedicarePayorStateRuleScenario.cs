using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

/// <summary>
/// Seeds encounter specifically configured for MedicarePayorStateRule testing.
/// Creates:
/// - Provider "SSM Health St Anthony Hospital - Midwest OK" in Texas (TX)
/// - "AL MEDICARE" payor (the "wrong" payor - state mismatch with provider)
/// - "TX MEDICARE" payor (the "correct" payor for BR to find and return)
/// - Patient with coverage to AL MEDICARE
/// - Encounter that will trigger MedicarePayorStateRule (provider TX != payor AL)
///
/// IMPORTANT: Payor names must be EXACTLY "AL MEDICARE" and "TX MEDICARE" (no suffix)
/// because MedicarePayorStateRule parses PrimaryPayorName expecting format "XX MEDICARE"
/// where XX is a 2-letter state code.
/// </summary>
public class MedicarePayorStateRuleScenario : ScenarioBase, ISeedScenario
{
    private int _count = 1;
    private string? _runKey;
    private bool _upsertByEncounterNumber;

    public MedicarePayorStateRuleScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => $"Medicare Payor State Rule ({_count} encounter{(_count > 1 ? "s" : "")})";

    /// <summary>
    /// Configure how many encounters to create
    /// </summary>
    public MedicarePayorStateRuleScenario WithCount(int count)
    {
        _count = count;
        return this;
    }

    public MedicarePayorStateRuleScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    public MedicarePayorStateRuleScenario WithUpsertByEncounterNumber(bool upsertByEncounterNumber = true)
    {
        _upsertByEncounterNumber = upsertByEncounterNumber;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        // Create the Medicare payors first (shared across all encounters)
        var alMedicare = await GetOrCreateMedicarePayorAsync("AL MEDICARE");
        var txMedicare = await GetOrCreateMedicarePayorAsync("TX MEDICARE");

        Console.WriteLine($"  ✓ Medicare Payors:");
        Console.WriteLine($"    → AL MEDICARE (ID: {alMedicare.Id}) - will be assigned to encounters");
        Console.WriteLine($"    → TX MEDICARE (ID: {txMedicare.Id}) - for BR to find as replacement");

        for (int i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            await CreateMedicarePayorStateMismatchEncounter(i + 1, alMedicare);
        }
    }

    private async Task<Encounter> CreateMedicarePayorStateMismatchEncounter(int index, Payor alMedicare)
    {
        Console.WriteLine($"  ✓ Creating Medicare Payor State Mismatch encounter {index}/{_count}...");

        var seedIdentity = BuildSeedIdentity(index);
        if (_upsertByEncounterNumber && seedIdentity is not null)
        {
            var existing = await _context.DbContext.Encounters
                .FirstOrDefaultAsync(
                    e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                        && e.LegacyAccountId == seedIdentity,
                    _context.CancellationToken);
            if (existing is not null)
            {
                _context.Register(existing);
                _context.RecordEncounterProcessed(created: false);
                Console.WriteLine($"    ↻ Reusing encounter: {existing.EncounterNumber}");
                return existing;
            }
        }

        // Create or reuse provider in Texas with a deterministic scenario-owned name.
        var provider = await CreateOrGetProvider(index);

        // Create a realistic fake patient; avoid scenario labels in patient names.
        var patient = await new PatientBuilder(_context)
            .WithAge(_context.Faker.Random.Int(67, 89))
            .WithResidenceState(UsStateCode.TX)
            .Build();

        // Create patient coverage linking to AL MEDICARE
        await new PatientCoverageBuilder(_context)
            .WithPatient(patient)
            .WithPayor(alMedicare)
            .WithOrder(1)
            .WithEffectiveDates(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow.AddYears(1))
            .Build();

        // Create encounter with AL MEDICARE as primary payor
        var encounter = await new EncounterBuilder(_context)
            .WithProvider(provider)
            .WithPatient(patient)
            .WithPrimaryPayor(alMedicare)
            .WithStatus(EncounterStatus.Approved) // Post-Approval trigger
            .WithDiagnoses(2)
            .WithCharges(3)
            .Build();

        if (seedIdentity is not null)
        {
            encounter.LegacySystem = EncounterNumberGenerator.SeedLegacySystem;
            encounter.LegacyAccountId = seedIdentity;
            encounter.EncounterNumber = EncounterNumberGenerator.Create(
                encounter.DateOfServiceDate ?? DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
                seedIdentity);
            _context.DbContext.Encounters.Update(encounter);
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
        }

        // Create encounter payor
        await new EncounterPayorBuilder(_context)
            .WithEncounter(encounter)
            .WithPayor(alMedicare)
            .WithOrder(1)
            .Build();

        if (_upsertByEncounterNumber)
        {
            _context.RecordEncounterProcessed(created: true);
        }

        Console.WriteLine($"    → Encounter: {encounter.EncounterNumber}");
        Console.WriteLine($"    → Provider: {provider.DisplayName} (State: TX)");
        Console.WriteLine($"    → Primary Payor: AL MEDICARE (State mismatch: AL != TX)");
        Console.WriteLine($"    → Status: {encounter.Status}");
        Console.WriteLine($"    → Expected: MedicarePayorStateRule will return add_patient_coverage to TX MEDICARE");

        return encounter;
    }

    private string? BuildSeedIdentity(int index)
    {
        return _runKey is null
            ? null
            : EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-MPS-{_runKey}-{index:000}");
    }

    private async Task<Provider> CreateOrGetProvider(int index)
    {
        var providerName = $"SSM Health St Anthony Hospital - Midwest OK #{BuildEntityKey(index)}";
        return await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName == providerName,
            p => p.DisplayName == providerName,
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .WithLegalName(providerName)
                    .WithDisplayName(providerName)
                    .WithState(UsStateCode.TX)
                    .WithBillingRulesEnabled();
                var provider = await providerBuilder.Build();
                await providerBuilder.WithOpenAccountingPeriod();
                return provider;
            });
    }

    private string BuildEntityKey(int index)
    {
        var runKey = _runKey is { Length: > 8 } ? _runKey[..8] : _runKey;
        return runKey is null ? index.ToString() : $"{runKey}-{index:000}";
    }

    /// <summary>
    /// Gets or creates a Medicare payor with the exact name specified.
    /// Reuses existing payor if found to avoid duplicate name conflicts.
    ///
    /// CRITICAL: Name must be exactly "XX MEDICARE" format for the rule to parse correctly.
    /// </summary>
    private async Task<Payor> GetOrCreateMedicarePayorAsync(string exactName)
    {
        var existing = await _context.DbContext.Payors
            .FirstOrDefaultAsync(p => p.InternalName == exactName, _context.CancellationToken);

        if (existing is not null)
        {
            _context.Register(existing);
            Console.WriteLine($"    → Found existing payor: {exactName}");
            return existing;
        }

        Console.WriteLine($"    → Creating new payor: {exactName}");
        return await new PayorBuilder(_context)
            .WithInternalName(exactName)
            .WithExternalName(exactName)
            .Build();
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("medicare-payor-state-rule");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("medicare-payor-state-rule", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-MPS-", cancellationToken);
            }

            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            var runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : context.FakerSeed.ToString();

            await WithRunKey(runKey)
                .WithUpsertByEncounterNumber(context.Mode != SeedRunMode.Append)
                .WithCount(GetInt(context, "encounterCount", 1))
                .Execute();

        });
    }

    async Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-MPS-", cancellationToken);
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
}