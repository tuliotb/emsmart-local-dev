using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

/// <summary>
/// Seeds encounter specifically configured for HCPCS ET (Emergency Transport) rule testing.
/// Creates:
/// - Provider in Texas with billing rules enabled
/// - Medicaid payor
/// - Patient with coverages
/// - Encounter with Emergent response type
/// - Diagnoses and charges
/// </summary>
public class HcpcsEtRuleScenario : ScenarioBase, ISeedScenario
{
    private int _count = 1;
    private EncounterBillingRuleType _ruleType = EncounterBillingRuleType.Post_Approval;

    public HcpcsEtRuleScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => $"HCPCS ET Rule ({_count} encounter{(_count > 1 ? "s" : "")})";

    /// <summary>
    /// Configure how many encounters to create
    /// </summary>
    public HcpcsEtRuleScenario WithCount(int count)
    {
        _count = count;
        return this;
    }

    /// <summary>
    /// Configure which rule type to use (defaults to Post_Approval)
    /// </summary>
    public HcpcsEtRuleScenario WithRuleType(EncounterBillingRuleType ruleType)
    {
        _ruleType = ruleType;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        for (int i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            await CreateHcpcsEtEncounter(i + 1);
        }
    }

    private async Task<Encounter> CreateHcpcsEtEncounter(int index)
    {
        Console.WriteLine($"  ✓ Creating HCPCS ET encounter {index}/{_count}...");

        // Create provider in Texas with billing rules enabled
        var providerBuilder = new ProviderBuilder(_context)
            .WithState(UsStateCode.TX)
            .WithBillingRulesEnabled();
        var provider = await providerBuilder.Build();

        // Note: WithOpenAccountingPeriod() still needs to be called after Build()
        // because it registers the period in context for other builders to use
        await providerBuilder.WithOpenAccountingPeriod();

        // Create Medicaid financial class and payor
        var financialClass = await new PayorFinancialClassBuilder(_context)
            .WithName("Medicaid")
            .Build();

        var payor = await new PayorBuilder(_context)
            .WithFinancialClass(financialClass)
            .Build();

        // Create patient with coverages
        var patient = await new PatientBuilder(_context)
            .WithCoverages(2)
            .Build();

        // Create Emergent response type
        var responseType = await new ResponseTypeBuilder(_context)
            .WithCategory(ResponseTypeCategory.Emergent)
            .Build();

        // Create encounter with diagnoses and charges
        var encounter = await new EncounterBuilder(_context)
            .WithProvider(provider)
            .WithPatient(patient)
            .WithPrimaryPayor(payor)
            .WithResponseType(responseType)
            .WithHcpcsModifierOverride()
            .WithStatus(GetInitialStatus())
            .WithDiagnoses(3)
            .WithCharges(5)
            .Build();

        Console.WriteLine($"    → Encounter: {encounter.EncounterNumber}");
        Console.WriteLine($"    → Provider: {provider.DisplayName} (TX)");
        Console.WriteLine($"    → Payor: {payor.InternalName ?? payor.ExternalName} (Medicaid)");
        Console.WriteLine($"    → Response Type: Emergent");
        Console.WriteLine($"    → Status: {encounter.Status}");

        return encounter;
    }

    private EncounterStatus GetInitialStatus()
    {
        return _ruleType switch
        {
            EncounterBillingRuleType.Post_Approval => EncounterStatus.Approved,
            EncounterBillingRuleType.Post_Creation => EncounterStatus.New,
            EncounterBillingRuleType.Post_Eligibility => EncounterStatus.Pending,
            _ => EncounterStatus.New
        };
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("hcpcs-et-rule");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => false;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("hcpcs-et-rule", context, async () =>
        {
            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            WithCount(GetInt(context, "encounterCount", 1));
            await Execute();

        });
    }

    Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("HcpcsEtRuleScenario is append-only and does not support cleanup.");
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