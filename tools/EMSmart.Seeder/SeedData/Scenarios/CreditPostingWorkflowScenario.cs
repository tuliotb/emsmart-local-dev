using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Seeds a small local graph for credit posting workflow development.
/// Uses existing builders only: credit types/credits, provider, payor, patient, and encounters with posted charges/credits.
/// </summary>
public class CreditPostingWorkflowScenario : ScenarioBase, ISeedScenario
{
    private int _count = 3;
    private string? _runKey;

    public CreditPostingWorkflowScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => $"Credit Posting Workflow ({_count} encounters)";

    public CreditPostingWorkflowScenario WithCount(int count)
    {
        _count = Math.Max(1, count);
        return this;
    }

    public CreditPostingWorkflowScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        var creditType = await _context.GetOrCreateSingle<CreditType>(
            ct => ct.Name == "Seeder Credit Posting Adjustment",
            ct => ct.Name == "Seeder Credit Posting Adjustment",
            async () => await new CreditTypeBuilder(_context)
                .WithName("Seeder Credit Posting Adjustment")
                .Enable()
                .Build());

        await _context.GetOrCreateSingle<Credit>(
            c => c.GeneralDescription == "Seeder Bulk Posting Credit",
            c => c.GeneralDescription == "Seeder Bulk Posting Credit",
            async () => await new CreditBuilder(_context)
                .WithName("Seeder Bulk Posting Credit")
                .WithCreditType(creditType)
                .WithAdjustmentType(CreditAdjustmentType.Manual_Contractual_Allowance)
                .Enable()
                .Build());

        var provider = await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName == "Seeder Credit Posting Provider",
            p => p.DisplayName == "Seeder Credit Posting Provider",
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .WithLegalName("Seeder Credit Posting Provider")
                    .WithDisplayName("Seeder Credit Posting Provider")
                    .WithBillingRulesEnabled();
                var createdProvider = await providerBuilder.Build();
                await providerBuilder.WithOpenAccountingPeriod();
                return createdProvider;
            });

        var payor = await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == "SEEDER CREDIT POSTING PAYOR",
            p => p.InternalName == "SEEDER CREDIT POSTING PAYOR",
            async () => await new PayorBuilder(_context)
                .WithInternalName("SEEDER CREDIT POSTING PAYOR")
                .WithExternalName("SEEDER CREDIT POSTING PAYOR")
                .Build());

        for (var i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var key = _runKey ?? (_context.Seed ?? 0).ToString();
            var seedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-CP-{key}-{i + 1:000}");
            var encounter = await _context.GetOrCreateSingle<Encounter>(
                e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                    && e.LegacyAccountId == seedIdentity,
                e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                    && e.LegacyAccountId == seedIdentity,
                async () =>
                {
                    var patient = await new PatientBuilder(_context)
                        .WithCoverages(c => c.WithPayor(payor).WithOrder(1))
                        .Build();

                    return await new EncounterBuilder(_context)
                        .WithProvider(provider)
                        .WithPatient(patient)
                        .WithPrimaryPayor(payor)
                        .WithStatus(EncounterStatus.Approved)
                        .WithSeedIdentity(seedIdentity)
                        .WithPostedCharges((10000, 2500), (7500, null))
                        .Build();
                });

            Console.WriteLine($"  ✓ Credit posting encounter ready: {encounter.EncounterNumber}");
        }
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("credit-posting");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("credit-posting", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-CP-", cancellationToken);
            }

            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            var runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : context.FakerSeed.ToString();

            WithRunKey(runKey);
            WithCount(GetInt(context, "encounterCount", 3));
            await Execute();

        });
    }

    async Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-CP-", cancellationToken);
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