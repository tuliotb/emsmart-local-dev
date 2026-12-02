using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

/// <summary>
/// Seeds encounters specifically configured for BLS/ALS rule testing (Post_Eligibility).
/// Creates:
/// - Provider with CAC non-review flags and billing rules enabled
/// - "BILL PATIENT" payor as primary payor
/// - Patient with specific coverage structure
/// - Encounter with Emergency response type, BLS/ALS level of service
/// - Specific charges with base rate and mileage HCPCS codes
///
/// This scenario tests the BLS/ALS rule which has 15+ conditions including:
/// - Status: NEW
/// - Primary Payor: BILL PATIENT
/// - Loaded mileage ≤ 50
/// - Level of Service: BLS or ALS
/// - Response Type: Emergency
/// - Provider CAC non-review flags enabled
/// - Specific HCPCS codes for charges
/// </summary>
public class BlsAlsRuleScenario : ScenarioBase, ISeedScenario
{
    private int _count = 1;
    private EncounterBillingRuleType _ruleType = EncounterBillingRuleType.Post_Eligibility;
    private string _levelOfService = "BLS";

    public BlsAlsRuleScenario(BuilderContext context)
        : base(context) { }

    protected override string ScenarioName =>
        $"BLS/ALS Rule - {_levelOfService} ({_count} encounter{(_count > 1 ? "s" : "")})";

    /// <summary>
    /// Configure how many encounters to create
    /// </summary>
    public BlsAlsRuleScenario WithCount(int count)
    {
        _count = count;
        return this;
    }

    /// <summary>
    /// Configure which rule type to use (defaults to Post_Eligibility)
    /// </summary>
    public BlsAlsRuleScenario WithRuleType(EncounterBillingRuleType ruleType)
    {
        _ruleType = ruleType;
        return this;
    }

    /// <summary>
    /// Configure which level of service to use: "BLS" or "ALS"
    /// </summary>
    public BlsAlsRuleScenario WithLevelOfService(string levelOfService)
    {
        _levelOfService = levelOfService;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        // Create required lookup data once (will be reused across all encounters)
        Console.WriteLine(
            "  → Creating lookup data (payor, HCPCS codes, level of service, response type, track)..."
        );

        var billPatientPayor = await GetBillPatientPayor();
        var levelOfService = await GetLevelOfService(_levelOfService);
        var emergencyResponse = await GetEmergencyResponseType();
        var regularTrack = await GetRegularTrack();

        // Create encounters
        for (int i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            await CreateBlsAlsEncounter(
                i + 1,
                billPatientPayor,
                levelOfService,
                emergencyResponse,
                regularTrack
            );
        }
    }

    private async Task<Encounter> CreateBlsAlsEncounter(
        int index,
        Payor billPatientPayor,
        LevelOfService levelOfService,
        ResponseType emergencyResponse,
        Track regularTrack
    )
    {
        Console.WriteLine($"  ✓ Creating BLS/ALS {_levelOfService} encounter {index}/{_count}...");

        // Create provider with CAC non-review flags enabled and billing rules
        // Demonstrates Enable/Disable methods (Phase 4) via WithCacNonReviewFlags()
        var providerBuilder = new ProviderBuilder(_context)
            .WithState(UsStateCode.MN)
            .WithCacNonReviewFlags() // Calls EnableCacLosNonReview(), EnableCacPriorityNonReview(), EnableCacMnNonReview()
            .WithBillingRulesEnabled();
        var provider = await providerBuilder.Build();

        // Create open accounting period
        await providerBuilder.WithOpenAccountingPeriod();

        // Create patient: adult (age 30), not a minor
        // Patient will have only "BILL PATIENT" coverage as primary payor
        var patient = await new PatientBuilder(_context)
            .WithAge(30)
            .WithResidenceState(UsStateCode.MN)
            .WithCoverages(1) // Single coverage
            .Build();

        // Update the coverage to be "BILL PATIENT" payor with active dates
        if (patient.PatientCoverages != null && patient.PatientCoverages.Count > 0)
        {
            var coverage = patient.PatientCoverages[0];
            coverage.PayorId = billPatientPayor.Id;
            coverage.Payor = billPatientPayor;
            coverage.PayorName = billPatientPayor.InternalName ?? billPatientPayor.ExternalName;
            coverage.Order = 1;
            coverage.EffectiveOnDate = DateTime.UtcNow.AddMonths(-1).SetKindUnspecified();
            coverage.EffectiveUntilDate = DateTime.UtcNow.AddMonths(1).SetKindUnspecified();
        }

        // Create encounter with all required configuration
        var seedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity(
            $"SEED-BLS-{DateTime.UtcNow:yyyyMMdd}-{_context.Random.Next(1000, 9999)}");

        // Note: This scenario cannot use named presets (ApplyPostEligibilityDefaults, etc.)
        // because it requires very specific configuration for BLS/ALS rule testing:
        // - Custom HCPCS codes (A0427, A0425) must be created inline
        // - Specific payor (BILL PATIENT), response type (Emergency), level of service
        // - Using WithCharge (singular) to create custom charges with specific HCPCS codes
        // - The variadic WithCharges (Phase 5) is for existing charges, not inline creation
        var encounter = await new EncounterBuilder(_context)
            .WithProvider(provider)
            .WithPatient(patient)
            .WithPrimaryPayor(billPatientPayor)
            .WithResponseType(emergencyResponse)
            .WithLevelOfService(levelOfService)
            .WithTrack(regularTrack)
            .WithStatus(EncounterStatus.New)
            .WithLoadedMileage(25) // Well under 50 mile limit
            .WithNote(note =>
                note.WithEligibilityVerificationCategory()
                    .WithCreatedByUser(123, "eligibility-checker")
                    .WithNote("Eligible: NO")
            )
            .WithCharge(1,
                charge => charge.WithDescription("ALS Base Rate"),
                chargeAttr => chargeAttr.WithHcpcs("A0427")
            )
            .WithCharge(2,
                charge => charge.WithDescription("Mileage"),
                chargeAttr => chargeAttr.WithHcpcs("A0425")
            )
            .Build();


        // Enhance encounter with specific configuration
        var dateOfService = DateTime.UtcNow.SetKindUnspecified();
        encounter.DateOfServiceDate = dateOfService;
        encounter.LegacySystem = EncounterNumberGenerator.SeedLegacySystem;
        encounter.LegacyAccountId = seedIdentity;
        encounter.EncounterNumber = EncounterNumberGenerator.Create(dateOfService, seedIdentity);

        // Save encounter to database
        _context.DbContext.Encounters.Update(encounter);
        await _context.DbContext.SaveChangesAsync(_context.CancellationToken);

        // Register in context for other builders
        _context.Register(encounter);

        Console.WriteLine($"    → Encounter: {encounter.EncounterNumber}");
        Console.WriteLine(
            $"    → Provider: {provider.DisplayName} (MN) - CAC Non-Review Flags Enabled"
        );
        Console.WriteLine(
            $"    → Payor: {billPatientPayor.InternalName ?? billPatientPayor.ExternalName} (BILL PATIENT)"
        );
        Console.WriteLine($"    → Level of Service: {_levelOfService}");
        Console.WriteLine($"    → Response Type: Emergency");
        Console.WriteLine($"    → Status: {encounter.Status}");
        Console.WriteLine($"    → Loaded Mileage: 25 miles");
        Console.WriteLine($"    → Rule Type: {_ruleType}");

        return encounter;
    }

    /// <summary>
    /// Get or create the "BILL PATIENT" payor
    /// Demonstrates GetOrCreateSingle pattern (Phase 7) with by-name lookup
    /// </summary>
    private async Task<Payor> GetBillPatientPayor()
    {
        return await _context.GetOrCreateSingleByName<Payor>(
            "BILL PATIENT",
            async () =>
            {
                var financialClass = await new PayorFinancialClassBuilder(_context)
                    .WithName("Self-Pay")
                    .Build();

                return await new PayorBuilder(_context)
                    .WithExternalName("BILL PATIENT")
                    .WithInternalName("BILL PATIENT")
                    .WithFinancialClass(financialClass)
                    .Build();
            }
        );
    }

    /// <summary>
    /// Get or create a level of service (BLS or ALS)
    /// Demonstrates GetOrCreateSingle pattern (Phase 7) with Enable method (Phase 4)
    /// </summary>
    private async Task<LevelOfService> GetLevelOfService(string levelOfService)
    {
        return await _context.GetOrCreateSingleByName<LevelOfService>(
            levelOfService,
            async () => await new LevelOfServiceBuilder(_context)
                .WithName(levelOfService)
                .Enable() // Phase 4: Enable/Disable methods
                .Build()
        );
    }

    /// <summary>
    /// Get or create an Emergency response type
    /// Demonstrates GetOrCreateSingle pattern (Phase 7) with predicate-based lookup
    /// </summary>
    private async Task<ResponseType> GetEmergencyResponseType()
    {
        return await _context.GetOrCreateSingle<ResponseType>(
            // Memory predicate
            rt => rt.Category == ResponseTypeCategory.Emergent,
            // DB predicate
            rt => rt.Category == ResponseTypeCategory.Emergent,
            // Factory
            async () => await new ResponseTypeBuilder(_context)
                .WithCategory(ResponseTypeCategory.Emergent)
                .WithName(ResponseTypeCategory.Emergent.ToString())
                .Build()
        );
    }

    /// <summary>
    /// Get or create a regular track (not "Review Pt Billing Track")
    /// Demonstrates GetOrCreateSingle pattern (Phase 7) with by-name lookup
    /// </summary>
    private async Task<Track> GetRegularTrack()
    {
        return await _context.GetOrCreateSingleByName<Track>(
            "Standard Track",
            async () => await new TrackBuilder(_context)
                .WithName("Standard Track")
                .Build()
        );
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("bls-als-rule");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => false;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("bls-als-rule", context, async () =>
        {
            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            WithCount(GetInt(context, "encounterCount", 1));
            var los = GetString(context, "levelOfService", "BLS");
            if (los != "BLS" && los != "ALS")
            {
                los = "BLS";
            }
            WithLevelOfService(los);
            await Execute();

        });
    }

    Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("BlsAlsRuleScenario is append-only and does not support cleanup.");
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

    private static string GetString(SeedRunContext context, string key, string defaultValue)
    {
        return context.Parameters.TryGetValue(key, out var value) && value is not null
            ? value.ToString() ?? defaultValue
            : defaultValue;
    }
}