using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Seeds encounters configured for billing rules testing.
/// Creates providers with billing rules enabled, patients with coverages,
/// and encounters with diagnoses and charges.
/// </summary>
public class BillingRulesScenario : ScenarioBase, ISeedScenario
{
    private EncounterBillingRuleType _ruleType;
    private int _count = 1;
    private string? _runKey;
    private bool _upsertByEncounterNumber;
    private UsStateCode? _providerState;
    private Action<PatientBuilder>? _patientCustomization;
    private Action<EncounterBuilder>? _encounterCustomization;

    public BillingRulesScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => $"Billing Rules ({_ruleType})";

    // Fluent configuration methods
    public BillingRulesScenario ForPostApproval()
    {
        _ruleType = EncounterBillingRuleType.Post_Approval;
        return this;
    }

    public BillingRulesScenario ForPostCreation()
    {
        _ruleType = EncounterBillingRuleType.Post_Creation;
        return this;
    }

    public BillingRulesScenario ForPostEligibility()
    {
        _ruleType = EncounterBillingRuleType.Post_Eligibility;
        return this;
    }

    public BillingRulesScenario WithCount(int count)
    {
        _count = count;
        return this;
    }

    public BillingRulesScenario WithProviderState(UsStateCode state)
    {
        _providerState = state;
        return this;
    }

    public BillingRulesScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    public BillingRulesScenario WithUpsertByEncounterNumber(bool upsertByEncounterNumber = true)
    {
        _upsertByEncounterNumber = upsertByEncounterNumber;
        return this;
    }

    public BillingRulesScenario WithCustomPatient(Action<PatientBuilder> customization)
    {
        _patientCustomization = customization;
        return this;
    }

    public BillingRulesScenario WithCustomEncounter(Action<EncounterBuilder> customization)
    {
        _encounterCustomization = customization;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        for (int i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            await CreateBillingRulesEncounter(i + 1);
        }
    }

    private async Task<Encounter> CreateBillingRulesEncounter(int index)
    {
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
                Console.WriteLine($"  ↻ Reusing encounter {index}/{_count}: {existing.EncounterNumber}");
                return existing;
            }
        }

        var provider = await CreateOrGetProvider(index);
        var payor = await CreateOrGetPayor(index);

        // Create patient with multiple coverages using variadic builder
        var patientBuilder = new PatientBuilder(_context)
            .WithCoverages(
                c => c.WithPayor(payor).WithOrder(1),
                c => c.WithPayor(payor).WithOrder(2)
            );
        _patientCustomization?.Invoke(patientBuilder);
        var patient = await patientBuilder.Build();

        // Create encounter with appropriate preset based on rule type
        var encounterBuilder = await ApplyRuleTypePreset(
            new EncounterBuilder(_context)
                .WithProvider(provider)
                .WithPatient(patient)
                .WithPrimaryPayor(payor)
        );

        if (seedIdentity is not null)
        {
            encounterBuilder.WithSeedIdentity(seedIdentity);
        }

        _encounterCustomization?.Invoke(encounterBuilder);
        var encounter = await encounterBuilder.Build();
        if (_upsertByEncounterNumber)
        {
            _context.RecordEncounterProcessed(created: true);
        }

        Console.WriteLine($"  ✓ Created encounter {index}/{_count}: {encounter.EncounterNumber}");

        return encounter;
    }

    private async Task<Provider> CreateOrGetProvider(int index)
    {
        if (_runKey is null)
        {
            var providerBuilder = new ProviderBuilder(_context)
                .WithStateIfProvided(_providerState)
                .WithBillingRulesEnabled();
            var provider = await providerBuilder.Build();
            await providerBuilder.WithOpenAccountingPeriod();
            return provider;
        }

        var providerName = $"SBR-{ShortRunKey()}-{RuleKey()}-{index:000}";
        return await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName == providerName,
            p => p.DisplayName == providerName,
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .WithStateIfProvided(_providerState)
                    .WithBillingRulesEnabled()
                    .WithLegalName(providerName)
                    .WithDisplayName(providerName);
                var provider = await providerBuilder.Build();
                await providerBuilder.WithOpenAccountingPeriod();
                return provider;
            });
    }

    private async Task<Payor> CreateOrGetPayor(int index)
    {
        if (_runKey is null)
        {
            return await new PayorBuilder(_context).Build();
        }

        var payorName = $"SBR-{ShortRunKey()}-{RuleKey()}-{index:000}";
        return await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == payorName,
            p => p.InternalName == payorName,
            async () => await new PayorBuilder(_context)
                .WithInternalName(payorName)
                .WithExternalName(payorName)
                .Build());
    }

    private string? BuildSeedIdentity(int index)
    {
        if (_runKey is null)
        {
            return null;
        }

        return EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-BR-{_runKey}-{RuleKey()}-{index:000}");
    }

    private string RuleKey() => _ruleType.ToString().Replace("_", string.Empty).ToUpperInvariant();

    private string ShortRunKey() => _runKey is { Length: > 8 } ? _runKey[..8] : _runKey ?? "default";

    /// <summary>
    /// Applies the appropriate named preset based on the configured rule type.
    /// Demonstrates the new preset pattern from Phase 6.
    /// </summary>
    private async Task<EncounterBuilder> ApplyRuleTypePreset(EncounterBuilder builder)
    {
        return _ruleType switch
        {
            EncounterBillingRuleType.Post_Approval => await builder.ApplyPostApprovalDefaults(),
            EncounterBillingRuleType.Post_Creation => await builder.ApplyPostCreationDefaults(),
            EncounterBillingRuleType.Post_Eligibility => await builder.ApplyPostEligibilityDefaults(),
            _ => await builder.ApplyPostCreationDefaults()
        };
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("billing-rules");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("billing-rules", context, async () =>
        {
            var runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : context.FakerSeed.ToString();

            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-BR-", cancellationToken);
            }

            // Ensure basic data
            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            var upsert = context.Mode != SeedRunMode.Append;

            await WithRunKey(runKey)
                .WithUpsertByEncounterNumber(upsert)
                .ForPostApproval()
                .WithCount(GetInt(context, "postApprovalCount", 10))
                .Execute();

            await WithRunKey(runKey)
                .WithUpsertByEncounterNumber(upsert)
                .ForPostCreation()
                .WithCount(GetInt(context, "postCreationCount", 5))
                .Execute();

            await WithRunKey(runKey)
                .WithUpsertByEncounterNumber(upsert)
                .ForPostEligibility()
                .WithCount(GetInt(context, "postEligibilityCount", 3))
                .Execute();

        });
    }

    async Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-BR-", cancellationToken);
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