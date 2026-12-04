using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;

/// <summary>
/// Seeds fundamental lookup data and codes required by all other scenarios
/// </summary>
public class BasicDataScenario : ScenarioBase, ISeedScenario
{
    private readonly CancellationToken _cancellationToken;

    public BasicDataScenario(BuilderContext context, CancellationToken cancellationToken = default) : base(context)
    {
        _cancellationToken = cancellationToken == default ? context.CancellationToken : cancellationToken;
    }

    protected override string ScenarioName => "Basic Data";

    protected override async Task ExecuteCore()
    {
        // Infrastructure
        await EnsureTable<ProcessingCenter>(3);
        await EnsureTable<Track>(5);
        await EnsureTable<Step>(10);

        // Lookup tables
        await EnsureTable<LevelOfService>(8);
        await EnsureTable<ResponseType>(6);
        await EnsureTable<LocationType>(15);
        await EnsureTable<ChargeType>(10);
        await EnsureTable<PayorType>(8);
        await EnsureTable<PayorFinancialClass>(12);
        await EnsureTable<TaxonomyCode>(20);
        await EnsureTable<EPcrVendor>(3);
        await EnsureTable<ChargeCategory>(5);
        await EnsureTable<ParentPayorOrganization>(10);
        await EnsureTable<CollectionAgency>(5);

        // Medical codes
        await EnsureTable<HcpcsCode>(50);
        await EnsureTable<Diagnosis>(100);

        // Charges (depends on HCPCS codes and charge types)
        await EnsureTable<Charge>(25);

        await EnsureTable<EncounterNoteCategory>(3);

        // Well-known entities (used by specific rule scenarios)
        await CreateWellKnownPayors();
        await CreateWellKnownResponseTypes();
        await CreateWellKnownLevelsOfService();
        await CreateWellKnownTracks();
        await EnsureTrackStepConfigurations();
        await BasicDataHelper.RegisterExistingReferenceData(_context, _cancellationToken);
    }

    private async Task EnsureTable<TEntity>(int count) where TEntity : class
    {
        var rows = await _context.DbContext.GetDbSet<TEntity>().ToListAsync(_cancellationToken);
        if (rows.Count == 0)
        {
            await CreateMany<TEntity>(count);
        }
        else
        {
            foreach (var row in rows)
            {
                _context.Register(row);
            }
        }
    }

    private async Task<PayorType> EnsurePayorType(string name)
    {
        var upper = name.ToUpperInvariant();
        return await _context.GetOrCreateSingle<PayorType>(
            pt => pt.Name != null && pt.Name.ToUpper() == upper,
            pt => pt.Name != null && pt.Name.ToUpper() == upper,
            async () => await new PayorTypeBuilder(_context)
                .WithName(name)
                .Build()
        );
    }

    private async Task CreateWellKnownPayors()
    {
        Console.WriteLine("  → Creating well-known payors...");

        var selfPayType = await EnsurePayorType("Self-Pay");
        var medicareType = await EnsurePayorType("Medicare");
        var medicaidType = await EnsurePayorType("Medicaid");

        // BILL PATIENT (self-pay) - use GetOrCreateSingle to avoid duplicates
        await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == "BILL PATIENT",
            p => p.InternalName == "BILL PATIENT",
            async () => await new PayorBuilder(_context)
                .WithInternalName("BILL PATIENT")
                .WithExternalName("BILL PATIENT")
                .WithPayorType(selfPayType)
                .WithIsSelfPay(true)
                .Build()
        );

        // MEDICARE
        await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == "MEDICARE",
            p => p.InternalName == "MEDICARE",
            async () => await new PayorBuilder(_context)
                .WithInternalName("MEDICARE")
                .WithExternalName("Medicare")
                .WithPayorType(medicareType)
                .Build()
        );

        // MEDICAID
        await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == "MEDICAID",
            p => p.InternalName == "MEDICAID",
            async () => await new PayorBuilder(_context)
                .WithInternalName("MEDICAID")
                .WithExternalName("Medicaid")
                .WithPayorType(medicaidType)
                .Build()
        );

        Console.WriteLine("    ✓ Created 3 well-known payors");
    }

    private async Task CreateWellKnownResponseTypes()
    {
        Console.WriteLine("  → Creating well-known response types...");

        // Emergency - use GetOrCreateSingle to avoid duplicates
        await _context.GetOrCreateSingle<ResponseType>(
            rt => rt.Name == "Emergency",
            rt => rt.Name == "Emergency",
            async () => await new ResponseTypeBuilder(_context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build()
        );

        // Non-Emergency
        await _context.GetOrCreateSingle<ResponseType>(
            rt => rt.Name == "Non-Emergency",
            rt => rt.Name == "Non-Emergency",
            async () => await new ResponseTypeBuilder(_context)
                .WithName("Non-Emergency")
                .WithCategory(ResponseTypeCategory.Non_Emergent)
                .Build()
        );

        Console.WriteLine("    ✓ Created 2 well-known response types");
    }

    private async Task CreateWellKnownLevelsOfService()
    {
        Console.WriteLine("  → Creating well-known levels of service...");

        // BLS - use GetOrCreateSingle to avoid duplicates
        await _context.GetOrCreateSingle<LevelOfService>(
            los => los.Name == "BLS",
            los => los.Name == "BLS",
            async () => await new LevelOfServiceBuilder(_context)
                .WithName("BLS")
                .Enable()
                .Build()
        );

        // ALS
        await _context.GetOrCreateSingle<LevelOfService>(
            los => los.Name == "ALS",
            los => los.Name == "ALS",
            async () => await new LevelOfServiceBuilder(_context)
                .WithName("ALS")
                .Enable()
                .Build()
        );

        Console.WriteLine("    ✓ Created 2 well-known levels of service");
    }

    private async Task CreateWellKnownTracks()
    {
        Console.WriteLine("  → Creating well-known tracks...");

        // Standard Track - use GetOrCreateSingle to avoid duplicates
        await _context.GetOrCreateSingle<Track>(
            t => t.Name == "Standard Track",
            t => t.Name == "Standard Track",
            async () => await new TrackBuilder(_context)
                .WithName("Standard Track")
                .Enable()
                .Build()
        );

        // Review Pt Billing Track
        await _context.GetOrCreateSingle<Track>(
            t => t.Name == "Review Pt Billing Track",
            t => t.Name == "Review Pt Billing Track",
            async () => await new TrackBuilder(_context)
                .WithName("Review Pt Billing Track")
                .Enable()
                .Build()
        );

        Console.WriteLine("    ✓ Created 2 well-known tracks");
    }

    private async Task EnsureTrackStepConfigurations()
    {
        if (await _context.DbContext.TrackStepConfigurations.AnyAsync(_cancellationToken))
        {
            return;
        }

        var tracks = await _context.DbContext.Tracks.OrderBy(t => t.Id).ToListAsync(_cancellationToken);
        var steps = await _context.DbContext.Steps.OrderBy(s => s.Id).Take(3).ToListAsync(_cancellationToken);
        if (tracks.Count == 0 || steps.Count == 0)
        {
            return;
        }

        foreach (var track in tracks)
        {
            for (short order = 1; order <= steps.Count; order++)
            {
                var config = new TrackStepConfiguration
                {
                    TrackId = track.Id,
                    StepId = steps[order - 1].Id,
                    Order = order,
                    AfterNumberOfDays = 0,
                    IsAgingReset = false,
                    IsSetInCollections = false,
                    IsSetInWageGarnishment = false,
                    IsSetInDebtSetOff = false,
                    IsEncounterForSubmissionTypeQueued = false,
                    IsInterestChargeAdded = false
                };
                _context.DbContext.TrackStepConfigurations.Add(config);
                _context.Register(config);
            }
        }

        await _context.DbContext.SaveChangesAsync(_cancellationToken);
        Console.WriteLine($"    ✓ Linked {steps.Count} steps to {tracks.Count} tracks");
    }

    // ===== ISeedScenario implementation =====

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("basic");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => false;

    async Task<SeedRunReport> ISeedScenario.RunAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("basic", context, async () =>
        {
            if (ReferenceDataProfileLoader.TryGetRequestedProfile(context.Parameters, out _))
            {
                await BasicDataHelper.EnsureAsync(context, cancellationToken);
            }
            else
            {
                await Execute();
            }
        });
    }

    Task ISeedScenario.CleanupAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("BasicDataScenario does not support cleanup.");
    }
}