using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Seeds local encounters positioned on a deterministic track/step chain for encounter advancement development.
/// </summary>
public class EncounterAdvancementWorkflowScenario : ScenarioBase, ISeedScenario
{
    private int _count = 3;
    private string? _runKey;

    public EncounterAdvancementWorkflowScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => $"Encounter Advancement Workflow ({_count} encounters)";

    public EncounterAdvancementWorkflowScenario WithCount(int count)
    {
        _count = Math.Max(1, count);
        return this;
    }

    public EncounterAdvancementWorkflowScenario WithRunKey(string? runKey)
    {
        _runKey = string.IsNullOrWhiteSpace(runKey) ? null : runKey;
        return this;
    }

    protected override async Task ExecuteCore()
    {
        var track = await _context.GetOrCreateSingle<Track>(
            t => t.Name == "Seeder Advancement Track",
            t => t.Name == "Seeder Advancement Track",
            async () => await new TrackBuilder(_context)
                .WithName("Seeder Advancement Track")
                .Enable()
                .Build());

        var intakeStep = await _context.GetOrCreateSingle<Step>(
            s => s.Name == "Seeder Intake Review",
            s => s.Name == "Seeder Intake Review",
            async () => await new StepBuilder(_context)
                .WithName("Seeder Intake Review")
                .Enable()
                .Build());

        var followUpStep = await _context.GetOrCreateSingle<Step>(
            s => s.Name == "Seeder Follow Up",
            s => s.Name == "Seeder Follow Up",
            async () => await new StepBuilder(_context)
                .WithName("Seeder Follow Up")
                .Enable()
                .Build());

        await _context.GetOrCreateSingle<TrackStepConfiguration>(
            c => c.TrackId == track.Id && c.StepId == intakeStep.Id && c.Order == 1,
            c => c.TrackId == track.Id && c.StepId == intakeStep.Id && c.Order == 1,
            async () => await new TrackStepConfigurationBuilder(_context)
                .WithTrack(track)
                .WithStep(intakeStep)
                .WithOrder(1)
                .WithAfterNumberOfDays(0)
                .Build());

        await _context.GetOrCreateSingle<TrackStepConfiguration>(
            c => c.TrackId == track.Id && c.StepId == followUpStep.Id && c.Order == 2,
            c => c.TrackId == track.Id && c.StepId == followUpStep.Id && c.Order == 2,
            async () => await new TrackStepConfigurationBuilder(_context)
                .WithTrack(track)
                .WithStep(followUpStep)
                .WithOrder(2)
                .WithAfterNumberOfDays(1)
                .Build());

        var provider = await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName == "Seeder Advancement Provider",
            p => p.DisplayName == "Seeder Advancement Provider",
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .WithLegalName("Seeder Advancement Provider")
                    .WithDisplayName("Seeder Advancement Provider")
                    .WithBillingRulesEnabled();
                var createdProvider = await providerBuilder.Build();
                await providerBuilder.WithOpenAccountingPeriod();
                return createdProvider;
            });

        var payor = await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == "SEEDER ADVANCEMENT PAYOR",
            p => p.InternalName == "SEEDER ADVANCEMENT PAYOR",
            async () => await new PayorBuilder(_context)
                .WithInternalName("SEEDER ADVANCEMENT PAYOR")
                .WithExternalName("SEEDER ADVANCEMENT PAYOR")
                .Build());

        for (var i = 0; i < _count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var key = _runKey ?? (_context.Seed ?? 0).ToString();
            var seedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-EA-{key}-{i + 1:000}");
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
                        .WithTrack(track)
                        .WithStep(intakeStep)
                        .WithStatus(EncounterStatus.New)
                        .WithTrackStepLastActionTimestamp(GetBaseTimestamp().AddDays(-(i + 1)))
                        .WithSeedIdentity(seedIdentity)
                        .Build();
                });

            Console.WriteLine($"  ✓ Advancement encounter ready: {encounter.EncounterNumber}");
        }
    }

    private DateTime GetBaseTimestamp()
    {
        return _runKey is null && !_context.Seed.HasValue
            ? DateTime.UtcNow
            : new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("encounter-advancement");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("encounter-advancement", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await CleanEncountersAndConfigsAsync(context, cancellationToken);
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
        await CleanEncountersAndConfigsAsync(context, cancellationToken);
    }

    private static async Task CleanEncountersAndConfigsAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(context.BuilderContext, "SEED-EA-", cancellationToken);

        var db = context.BuilderContext.DbContext;
        var configs = await db.TrackStepConfigurations
            .Where(c => c.Track != null && c.Track.Name == "Seeder Advancement Track")
            .ToListAsync(cancellationToken);
        if (configs.Count > 0)
        {
            db.TrackStepConfigurations.RemoveRange(configs);
            await db.SaveChangesAsync(cancellationToken);
        }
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