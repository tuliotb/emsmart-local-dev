using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Example scenario demonstrating all modern seed data patterns (Phases 1-8).
/// Use this as a reference for creating new scenarios.
/// </summary>
/// <remarks>
/// This scenario showcases:
/// <list type="bullet">
///   <item><description><b>Phase 4:</b> Enable/Disable methods for boolean flags</description></item>
///   <item><description><b>Phase 5:</b> Variadic collection builders (WithCoverages, WithNotes, WithDiagnoses, WithCharges)</description></item>
///   <item><description><b>Phase 6:</b> Named presets (ApplyMedicareDefaults, ApplyPostApprovalDefaults, etc.)</description></item>
///   <item><description><b>Phase 7:</b> GetOrCreateSingle pattern for reusing entities</description></item>
/// </list>
/// <para>
/// This scenario is for documentation purposes only and is not intended to be run.
/// To enable it, register it in SeedDataRunner.cs.
/// </para>
/// </remarks>
public class ExampleModernPatternsScenario : ScenarioBase
{
    public ExampleModernPatternsScenario(BuilderContext context) : base(context) { }

    protected override string ScenarioName => "Example Modern Patterns";

    protected override async Task ExecuteCore()
    {
        // =============================================================================
        // PATTERN 1: Named Presets (Phase 6)
        // =============================================================================
        // Named presets apply common configuration bundles with sensible defaults
        // Available presets: ApplyMedicareDefaults(), ApplyEmergencyDefaults(),
        // ApplyPostApprovalDefaults(), ApplyPostCreationDefaults(), ApplyPostEligibilityDefaults()

        var provider = await new ProviderBuilder(_context)
            .WithLegalName("Example Provider")
            .WithBillingRulesEnabled()
            .Build();

        await new ProviderBuilder(_context).WithOpenAccountingPeriod();

        // Example: Medicare preset configures status, diagnoses, charges automatically
        var medicareEncounterBuilder = await new EncounterBuilder(_context)
            .ApplyMedicareDefaults();  // Sets: Approved status, diagnoses, charges, flags

        var medicareEncounter = await medicareEncounterBuilder
            .WithProvider(provider)
            .WithPatient(await GetExamplePatient())
            .WithLoadedMileage(45m)  // Override preset default (was 10-40 random)
            .Build();

        Console.WriteLine($"  ✓ Created Medicare encounter: {medicareEncounter.EncounterNumber}");

        // =============================================================================
        // PATTERN 2: Variadic Collection Builders (Phase 5)
        // =============================================================================
        // Create multiple related entities in a single fluent call
        // Available: WithCoverages(...), WithNotes(...), WithDiagnoses(...), WithCharges(...)

        var medicarePayor = await GetMedicarePayor();
        var medicaidPayor = await GetMedicaidPayor();

        var patientWithMultipleCoverages = await new PatientBuilder(_context)
            .WithFirstName("Jane")
            .WithLastName("Doe")
            .WithCoverages(
                c => c.WithPayor(medicarePayor).WithOrder(1),
                c => c.WithPayor(medicaidPayor).WithOrder(2)
            )
            .Build();

        Console.WriteLine($"  ✓ Created patient with {patientWithMultipleCoverages.PatientCoverages?.Count ?? 0} coverages");

        // Example: Multiple diagnoses
        var diagnosis1 = await _context.GetRandomOrCreate<Diagnosis>();
        var diagnosis2 = await _context.GetRandomOrCreate<Diagnosis>();
        var diagnosis3 = await _context.GetRandomOrCreate<Diagnosis>();

        var encounterWithDiagnoses = await new EncounterBuilder(_context)
            .WithProvider(provider)
            .WithPatient(patientWithMultipleCoverages)
            .WithStatus(EncounterStatus.New)
            .WithPrimaryDiagnosis(d => d.WithDiagnosis(diagnosis1))
            .WithDiagnoses(
                d => d.WithDiagnosis(diagnosis2).WithOrder(2),
                d => d.WithDiagnosis(diagnosis3).WithOrder(3)
            )
            .Build();

        Console.WriteLine($"  ✓ Created encounter with {encounterWithDiagnoses.EncounterDiagnoses?.Count ?? 0} diagnoses");

        // Example: Multiple notes using variadic WithNotes
        var encounterWithNotesBuilder = await new EncounterBuilder(_context)
            .ApplyPostApprovalDefaults();  // Provides base encounter setup

        var encounterWithNotes = await encounterWithNotesBuilder
            .WithProvider(provider)
            .WithPatient(patientWithMultipleCoverages)
            .Build();

        Console.WriteLine($"  ✓ Created encounter with {encounterWithNotes.EncounterNotes?.Count ?? 0} notes");

        // =============================================================================
        // PATTERN 3: Enable/Disable Methods (Phase 4)
        // =============================================================================
        // Cleaner boolean flag setting with semantic methods

        var providerWithFlags = await new ProviderBuilder(_context)
            .WithLegalName("Provider with Flags")
            .EnableCacLosNonReview()      // Instead of: .WithFlag(p => p.IsCacLosNonReview = true)
            .EnableCacPriorityNonReview()
            .EnableCacMnNonReview()
            .WithBillingRulesEnabled()
            .Build();

        Console.WriteLine($"  ✓ Created provider with CAC flags enabled");

        // Example: Level of Service with Enable
        var blsLevel = await new LevelOfServiceBuilder(_context)
            .WithName("BLS Example")
            .Enable()  // Instead of: .AsEnabled(true)
            .Build();

        Console.WriteLine($"  ✓ Created enabled level of service: {blsLevel.Name}");

        // =============================================================================
        // PATTERN 4: Combined Patterns
        // =============================================================================
        // Named preset + variadic builders + enable methods

        var comprehensiveBuilder = await new EncounterBuilder(_context)
            .ApplyPostApprovalDefaults();  // Sets status, note, diagnoses, charges

        var comprehensiveEncounter = await comprehensiveBuilder
            .WithProvider(providerWithFlags)
            .WithPatient(patientWithMultipleCoverages)
            .WithLoadedMileage(30m)  // Override preset
            .Build();

        Console.WriteLine($"  ✓ Created comprehensive encounter: {comprehensiveEncounter.EncounterNumber}");

        // =============================================================================
        // PATTERN 5: GetOrCreateSingle (Phase 7)
        // =============================================================================
        // Reuse entities across scenario runs, avoiding duplicates

        Console.WriteLine("\n  → Demonstrating GetOrCreateSingle pattern...");

        // Example 1: By name lookup
        var billPatient = await GetBillPatientPayor();
        Console.WriteLine($"    ✓ Got/Created BILL PATIENT payor: {billPatient.Id}");

        // Example 2: By predicate lookup
        var emergencyResponse = await GetEmergencyResponseType();
        Console.WriteLine($"    ✓ Got/Created Emergency response type: {emergencyResponse.Id}");

        // Example 3: Simple by-name with single entity
        var standardTrack = await _context.GetOrCreateSingleByName<Track>(
            "Standard Track",
            async () => await new TrackBuilder(_context)
                .WithName("Standard Track")
                .Enable()
                .Build()
        );
        Console.WriteLine($"    ✓ Got/Created Standard Track: {standardTrack.Id}");
    }

    // =============================================================================
    // Helper Methods - Demonstrating GetOrCreateSingle Pattern
    // =============================================================================

    /// <summary>
    /// Example patient for demonstrations
    /// </summary>
    private async Task<Patient> GetExamplePatient()
    {
        var payor = await GetMedicarePayor();

        return await new PatientBuilder(_context)
            .WithFirstName("John")
            .WithLastName("Example")
            .WithAge(70)
            .WithCoverages(
                c => c.WithPayor(payor).WithOrder(1)
            )
            .Build();
    }

    /// <summary>
    /// Get or create the "BILL PATIENT" payor
    /// Demonstrates GetOrCreateSingle by-name pattern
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
    /// Get or create Medicare payor
    /// Demonstrates GetOrCreateSingle by-name pattern
    /// </summary>
    private async Task<Payor> GetMedicarePayor()
    {
        return await _context.GetOrCreateSingleByName<Payor>(
            "MEDICARE",
            async () => await new PayorBuilder(_context)
                .WithInternalName("MEDICARE")
                .WithExternalName("Medicare")
                .Build()
        );
    }

    /// <summary>
    /// Get or create Medicaid payor
    /// Demonstrates GetOrCreateSingle by-name pattern
    /// </summary>
    private async Task<Payor> GetMedicaidPayor()
    {
        return await _context.GetOrCreateSingleByName<Payor>(
            "MEDICAID",
            async () => await new PayorBuilder(_context)
                .WithInternalName("MEDICAID")
                .WithExternalName("Medicaid")
                .Build()
        );
    }

    /// <summary>
    /// Get or create Emergency response type
    /// Demonstrates GetOrCreateSingle by-predicate pattern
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
                .WithName("Emergency")
                .Build()
        );
    }
}