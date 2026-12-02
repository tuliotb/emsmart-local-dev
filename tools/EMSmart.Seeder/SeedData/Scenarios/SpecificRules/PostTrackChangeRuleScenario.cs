using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

public class PostTrackChangeRuleScenario : ScenarioBase, ISeedScenario
{
    private readonly List<PostTrackChangeRule> _rules;
    private string? _runKey;
    private bool _upsertByEncounterNumber;

    public PostTrackChangeRuleScenario(BuilderContext context) : base(context)
    {
        _rules =
        [
            new()
            {
                Track = "Write off to Medicaid C/A",
                FinancialClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Medicaid", "Medicaid MCO" },
                CreditName = "Manual C/A - Medicaid",
                Count = 5
            },
            new()
            {
                Track = "Subscriber Allowance",
                FinancialClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Patient" },
                CreditName = "Subscriber Allowance",
                Count = 5
            },
            new()
            {
                Track = "Default",
                FinancialClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Default" },
                CreditName = "Contractual Adjustment",
                Count = 5
            }
        ];
    }

    protected override string ScenarioName => $"Post Track Change Rule ({_rules.Sum(r => r.Count)} encounters)";

    public PostTrackChangeRuleScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    public PostTrackChangeRuleScenario WithUpsertByEncounterNumber(bool upsertByEncounterNumber = true)
    {
        _upsertByEncounterNumber = upsertByEncounterNumber;
        return this;
    }

    public PostTrackChangeRuleScenario WithCountPerRule(int count)
    {
        var safeCount = Math.Max(1, count);
        foreach (var rule in _rules)
        {
            rule.Count = safeCount;
        }

        return this;
    }

    protected override async Task ExecuteCore()
    {
        // Step 1: Create well-known Credit entities used by billing rules
        await CreateWellKnownCredits();

        // Step 2: Create encounters for each rule configuration
        foreach (var rule in _rules)
        {
            await CreateEncountersForRule(rule);
        }
    }

    private async Task CreateWellKnownCredits()
    {
        Console.WriteLine("  → Creating well-known credits for billing rules...");

        // Ensure CreditType exists first
        var creditType = await _context.GetOrCreateSingle<CreditType>(
            ct => ct.Name == "Adjustment",
            ct => ct.Name == "Adjustment",
            async () => await new CreditTypeBuilder(_context)
                .WithName("Adjustment")
                .Enable()
                .Build()
        );

        // Manual C/A - Medicaid (used by Medicaid write-off rules)
        await _context.GetOrCreateSingle<Credit>(
            c => c.GeneralDescription == "Manual C/A - Medicaid",
            c => c.GeneralDescription == "Manual C/A - Medicaid",
            async () => await new CreditBuilder(_context)
                .AsManualContractualAllowanceMedicaid()
                .WithCreditType(creditType)
                .Build()
        );

        // Subscriber Allowance (used by patient billing rules)
        await _context.GetOrCreateSingle<Credit>(
            c => c.GeneralDescription == "Subscriber Allowance",
            c => c.GeneralDescription == "Subscriber Allowance",
            async () => await new CreditBuilder(_context)
                .AsSubscriberAllowance()
                .WithCreditType(creditType)
                .Build()
        );

        // Contractual Adjustment (generic adjustment)
        await _context.GetOrCreateSingle<Credit>(
            c => c.GeneralDescription == "Contractual Adjustment",
            c => c.GeneralDescription == "Contractual Adjustment",
            async () => await new CreditBuilder(_context)
                .AsContractualAdjustment()
                .WithCreditType(creditType)
                .Build()
        );

        // Write-off (for bad debt scenarios)
        await _context.GetOrCreateSingle<Credit>(
            c => c.GeneralDescription == "Write-off",
            c => c.GeneralDescription == "Write-off",
            async () => await new CreditBuilder(_context)
                .AsWriteOff()
                .WithCreditType(creditType)
                .Build()
        );

        Console.WriteLine("    ✓ Created 4 well-known credits");
    }

    private async Task CreateEncountersForRule(PostTrackChangeRule rule)
    {
        Console.WriteLine($"  ✓ Creating {rule.Count} encounters for Track '{rule.Track}'...");

        var track = await _context.GetOrCreateSingleByName<Track>(
            rule.Track,
            async () => await new TrackBuilder(_context).WithName(rule.Track).Build());

        var financialClasses = new List<PayorFinancialClass>();
        foreach (var fcName in rule.FinancialClasses)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var financialClass = await _context.GetOrCreateSingleByName<PayorFinancialClass>(
                fcName,
                async () => await new PayorFinancialClassBuilder(_context).WithName(fcName).Build());
            financialClasses.Add(financialClass);
        }

        for (int i = 0; i < rule.Count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var seedIdentity = BuildSeedIdentity(rule.Track, i + 1);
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
                    continue;
                }
            }

            var entityKey = BuildEntityKey(rule.Track, i + 1);
            var provider = await CreateOrGetProvider(entityKey);

            var financialClass = financialClasses.ElementAt(_context.Random.Next(financialClasses.Count));

            var payor = await CreateOrGetPayor(financialClass, entityKey);

            var patient = await new PatientBuilder(_context).WithCoverages(1).Build();

            // Create encounters with specific charge/credit configurations
            var encounterBuilder = new EncounterBuilder(_context)
                .WithProvider(provider)
                .WithPatient(patient)
                .WithPrimaryPayor(payor)
                .WithTrack(track)
                .WithStatus(GetRandomStatus())
                .WithTrackStepLastActionTimestamp(GetRandomTimestamp());

            if (seedIdentity is not null)
            {
                encounterBuilder.WithSeedIdentity(seedIdentity);
            }

            // Create different charge configurations based on encounter index
            // This ensures variety in testing scenarios
            switch (i % 3)
            {
                case 0:
                    // Scenario 1: Single posted charge with full balance (no credits)
                    // Total balance: $150.00
                    encounterBuilder.WithPostedCharges((15000, null));
                    break;
                case 1:
                    // Scenario 2: Multiple charges, one with partial credit
                    // Charge 1: $100.00 (no credits) -> Outstanding: $100.00
                    // Charge 2: $200.00 with $50.00 credit -> Outstanding: $150.00
                    // Total remaining balance: $250.00
                    encounterBuilder.WithPostedCharges(
                        (10000, null),
                        (20000, 5000)
                    );
                    break;
                case 2:
                    // Scenario 3: Multiple charges with varying balances and credits
                    // Charge 1: $75.00 with $25.00 credit -> Outstanding: $50.00
                    // Charge 2: $125.00 (no credits) -> Outstanding: $125.00
                    // Charge 3: $50.00 with $30.00 credit -> Outstanding: $20.00
                    // Total remaining balance: $195.00
                    encounterBuilder.WithPostedCharges(
                        (7500, 2500),
                        (12500, null),
                        (5000, 3000)
                    );
                    break;
            }

            var encounter = await encounterBuilder.Build();
            if (_upsertByEncounterNumber)
            {
                _context.RecordEncounterProcessed(created: true);
            }

            var outstandingBalance = CalculateOutstandingBalance(encounter);
            Console.WriteLine($"    → Encounter: {encounter.EncounterNumber}, Track: {track.Name}, Financial Class: {financialClass.Name}, Status: {encounter.Status}, Outstanding: ${outstandingBalance / 100m:F2}");
        }
    }

    private static int CalculateOutstandingBalance(Encounter encounter)
    {
        if (encounter.EncounterTransactions == null)
        {
            return 0;
        }

        var chargeBalance = encounter.EncounterTransactions
            .Where(t => t.Type == EncounterTransactionType.Charge
                     && t.Status == EncounterTransactionStatus.Posted
                     && t.IsReversed != true)
            .Sum(t => t.BalanceAmount ?? 0);

        var creditBalance = encounter.EncounterTransactions
            .Where(t => t.Type == EncounterTransactionType.Credit
                     && t.Status == EncounterTransactionStatus.Posted)
            .Sum(t => t.BalanceAmount ?? 0);

        return chargeBalance - creditBalance;
    }

    private async Task<Provider> CreateOrGetProvider(string? entityKey)
    {
        if (entityKey is null)
        {
            var providerBuilder = new ProviderBuilder(_context).WithBillingRulesEnabled();
            var provider = await providerBuilder.Build();
            await providerBuilder.WithOpenAccountingPeriod();
            return provider;
        }

        var providerName = $"PTC-{entityKey}";
        return await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName == providerName,
            p => p.DisplayName == providerName,
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .WithBillingRulesEnabled()
                    .WithLegalName(providerName)
                    .WithDisplayName(providerName);
                var provider = await providerBuilder.Build();
                await providerBuilder.WithOpenAccountingPeriod();
                return provider;
            });
    }

    private async Task<Payor> CreateOrGetPayor(PayorFinancialClass financialClass, string? entityKey)
    {
        if (entityKey is null)
        {
            return await new PayorBuilder(_context)
                .WithFinancialClass(financialClass)
                .Build();
        }

        var payorName = $"PTC-{entityKey}";
        return await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == payorName,
            p => p.InternalName == payorName,
            async () => await new PayorBuilder(_context)
                .WithInternalName(payorName)
                .WithExternalName(payorName)
                .WithFinancialClass(financialClass)
                .Build());
    }

    private string? BuildSeedIdentity(string trackName, int index)
    {
        if (_runKey is null)
        {
            return null;
        }

        var trackKey = new string(trackName.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-PTC-{_runKey}-{trackKey}-{index:000}");
    }

    private string? BuildEntityKey(string trackName, int index)
    {
        if (_runKey is null)
        {
            return null;
        }

        var trackKey = new string(trackName.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (trackKey.Length > 16)
        {
            trackKey = trackKey[..16];
        }

        return $"{ShortRunKey()}-{trackKey}-{index:000}";
    }

    private string ShortRunKey() => _runKey is { Length: > 8 } ? _runKey[..8] : _runKey ?? "default";

    private EncounterStatus GetRandomStatus()
    {
        var statuses = new[] { EncounterStatus.Approved, EncounterStatus.Submitted, EncounterStatus.On_Hold };
        return statuses[_context.Random.Next(statuses.Length)];
    }

    private DateTime GetRandomTimestamp()
    {
        var hours = _context.Random.Next(0, 12);
        var minutes = _context.Random.Next(0, 60);
        var seconds = _context.Random.Next(0, 60);
        var baseTimestamp = _runKey is null
            ? DateTime.UtcNow
            : new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        return baseTimestamp.AddHours(-hours).AddMinutes(-minutes).AddSeconds(-seconds);
    }

    public record PostTrackChangeRule
    {
        public string Track { get; init; } = string.Empty;
        public HashSet<string> FinancialClasses { get; init; } = new();
        public string CreditName { get; init; } = string.Empty;
        public int Count { get; set; }
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("post-track-change-rule");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("post-track-change-rule", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-PTC-", cancellationToken);
            }

            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            var runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : context.FakerSeed.ToString();

            await WithRunKey(runKey)
                .WithUpsertByEncounterNumber(context.Mode != SeedRunMode.Append)
                .WithCountPerRule(GetInt(context, "encounterCount", 3))
                .Execute();

        });
    }

    async Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-PTC-", cancellationToken);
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