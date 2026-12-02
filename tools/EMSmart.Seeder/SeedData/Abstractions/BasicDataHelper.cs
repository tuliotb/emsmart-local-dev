using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

/// <summary>
/// Static helper for automatically ensuring basic reference data exists before running a scenario.
/// Also registers existing lookup entities into the BuilderContext cache so builders can reference them.
/// </summary>
public static class BasicDataHelper
{
    /// <summary>
    /// Ensures basic reference data exists for a full seed run. When the run requests a curated
    /// reference-data profile, imports that profile and uses builders only as fallback for data
    /// not present in the stage-current export.
    /// </summary>
    public static async Task EnsureAsync(SeedRunContext context, CancellationToken cancellationToken = default)
    {
        if (ReferenceDataProfileLoader.TryGetRequestedProfile(context.Parameters, out var profileName))
        {
            if (context.HasReferenceData)
            {
                await RegisterExistingReferenceData(context.BuilderContext, cancellationToken);
                return;
            }

            var result = await ReferenceDataImporter.ImportAsync(context.BuilderContext, profileName, cancellationToken);
            context.MarkReferenceDataImported();
            context.Warnings.AddRange(result.ToRunWarnings());
            await EnsureBuilderFallbacksAsync(context.BuilderContext, cancellationToken);
            await RegisterExistingReferenceData(context.BuilderContext, cancellationToken);
            return;
        }

        await EnsureAsync(context.BuilderContext, cancellationToken);
    }

    /// <summary>Ensures each reference table has data and caches its rows for builders.</summary>
    public static Task EnsureAsync(BuilderContext builderContext, CancellationToken cancellationToken = default)
    {
        return new BasicDataScenario(builderContext, cancellationToken).Execute();
    }

    private static async Task EnsureBuilderFallbacksAsync(BuilderContext builderContext, CancellationToken cancellationToken)
    {
        var db = builderContext.DbContext;

        if (!await db.ResponseTypes.AnyAsync(cancellationToken))
        {
            await new ResponseTypeBuilder(builderContext)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build();
            await new ResponseTypeBuilder(builderContext)
                .WithName("Non-Emergency")
                .WithCategory(ResponseTypeCategory.Non_Emergent)
                .Build();
        }

        if (!await db.LocationTypes.AnyAsync(cancellationToken))
        {
            await builderContext.CreateMany<LocationType>(8);
        }

        if (!await db.EncounterNoteCategories.AnyAsync(cancellationToken))
        {
            await builderContext.CreateMany<EncounterNoteCategory>(3);
        }

        await GetOrCreateSelfPayPayor(builderContext, cancellationToken);
        await GetOrCreateMedicarePayor(builderContext, cancellationToken: cancellationToken);
        await GetOrCreateMedicaidPayor(builderContext, cancellationToken: cancellationToken);

        await builderContext.GetOrCreateSingle<LevelOfService>(
            los => los.Name == "BLS",
            los => los.Name == "BLS",
            async () => await new LevelOfServiceBuilder(builderContext).WithName("BLS").Enable().Build());
        await builderContext.GetOrCreateSingle<LevelOfService>(
            los => los.Name == "ALS",
            los => los.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builderContext).WithName("ALS").Enable().Build());

        await builderContext.GetOrCreateSingle<Track>(
            track => track.Name == "Standard Track",
            track => track.Name == "Standard Track",
            async () => await new TrackBuilder(builderContext).WithName("Standard Track").Enable().Build());
        await builderContext.GetOrCreateSingle<Track>(
            track => track.Name == "Review Pt Billing Track",
            track => track.Name == "Review Pt Billing Track",
            async () => await new TrackBuilder(builderContext).WithName("Review Pt Billing Track").Enable().Build());
    }

    public static Task<Payor> GetOrCreateSelfPayPayor(
        BuilderContext builderContext,
        CancellationToken cancellationToken = default)
    {
        return GetOrCreatePayorByAliases(
            builderContext,
            new[] { "BILL PATIENT" },
            fallbackInternalName: "BILL PATIENT",
            fallbackExternalName: "BILL PATIENT",
            cancellationToken);
    }

    public static Task<Payor> GetOrCreateMedicarePayor(
        BuilderContext builderContext,
        UsStateCode? state = null,
        CancellationToken cancellationToken = default)
    {
        return GetOrCreatePayorByAliases(
            builderContext,
            BuildMedicareAliases(state),
            fallbackInternalName: "MEDICARE",
            fallbackExternalName: "Medicare",
            cancellationToken);
    }

    public static Task<Payor> GetOrCreateMedicaidPayor(
        BuilderContext builderContext,
        UsStateCode? state = null,
        CancellationToken cancellationToken = default)
    {
        return GetOrCreatePayorByAliases(
            builderContext,
            BuildMedicaidAliases(state),
            fallbackInternalName: "MEDICAID",
            fallbackExternalName: "Medicaid",
            cancellationToken);
    }

    public static Task<Payor> GetOrCreateCommercialPayor(
        BuilderContext builderContext,
        CancellationToken cancellationToken = default)
    {
        return GetOrCreatePayorByAliases(
            builderContext,
            new[] { "NC BCBS", "AETNA", "UNITED HEALTHCARE - 2", "CIGNA - 1", "HUMANA", "COMMERCIAL" },
            fallbackInternalName: "COMMERCIAL",
            fallbackExternalName: "Commercial",
            cancellationToken);
    }

    private static IReadOnlyList<string> BuildMedicareAliases(UsStateCode? state)
    {
        var aliases = new List<string>();
        if (state == UsStateCode.TX)
        {
            aliases.Add("TX MEDICARE");
        }
        else if (state == UsStateCode.AL)
        {
            aliases.Add("AL MEDICARE");
        }
        else if (state == UsStateCode.NC)
        {
            aliases.Add("NC MEDICARE");
        }

        aliases.AddRange(new[] { "NC MEDICARE", "RR MEDICARE", "VA MEDICARE", "MEDICARE" });
        return aliases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<string> BuildMedicaidAliases(UsStateCode? state)
    {
        var aliases = new List<string>();
        if (state == UsStateCode.TX)
        {
            aliases.Add("TX MEDICAID");
        }
        else if (state == UsStateCode.AL)
        {
            aliases.Add("AL MEDICAID");
        }
        else if (state == UsStateCode.NC)
        {
            aliases.Add("NC MEDICAID");
        }

        aliases.AddRange(new[] { "NC MEDICAID", "TX MEDICAID", "AL MEDICAID", "MEDICAID" });
        return aliases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task<Payor> GetOrCreatePayorByAliases(
        BuilderContext builderContext,
        IReadOnlyList<string> aliases,
        string fallbackInternalName,
        string fallbackExternalName,
        CancellationToken cancellationToken)
    {
        foreach (var alias in aliases)
        {
            var cached = builderContext.GetCreated<Payor>()
                .FirstOrDefault(payor => string.Equals(payor.InternalName, alias, StringComparison.OrdinalIgnoreCase));
            if (cached is not null)
            {
                return cached;
            }
        }

        var dbMatches = await builderContext.DbContext.Payors
            .Where(payor => payor.InternalName != null && aliases.Contains(payor.InternalName))
            .ToListAsync(cancellationToken);

        foreach (var alias in aliases)
        {
            var fromDb = dbMatches.FirstOrDefault(payor => string.Equals(payor.InternalName, alias, StringComparison.OrdinalIgnoreCase));
            if (fromDb is not null)
            {
                builderContext.Register(fromDb);
                return fromDb;
            }
        }

        return await new PayorBuilder(builderContext)
            .WithInternalName(fallbackInternalName)
            .WithExternalName(fallbackExternalName)
            .Build();
    }

    /// <summary>
    /// Registers all existing lookup entities from the database into the BuilderContext cache.
    /// This enables scenarios to reuse seeded lookup data via GetRandomOrCreate / GetOrCreateSingle.
    /// </summary>
    public static async Task RegisterExistingReferenceData(BuilderContext builderContext, CancellationToken cancellationToken = default)
    {
        var db = builderContext.DbContext;

        await RegisterExisting(builderContext, db.ProcessingCenters, cancellationToken);
        await RegisterExisting(builderContext, db.Tracks, cancellationToken);
        await RegisterExisting(builderContext, db.Steps, cancellationToken);
        await RegisterExisting(builderContext, db.TrackStepConfigurations, cancellationToken);
        await RegisterExisting(builderContext, db.LevelsOfService, cancellationToken);
        await RegisterExisting(builderContext, db.ResponseTypes, cancellationToken);
        await RegisterExisting(builderContext, db.EncounterNoteCategories, cancellationToken);
        await RegisterExisting(builderContext, db.LocationTypes, cancellationToken);
        await RegisterExisting(builderContext, db.ChargeTypes, cancellationToken);
        await RegisterExisting(builderContext, db.PayorTypes, cancellationToken);
        await RegisterExisting(builderContext, db.PayorFinancialClasses, cancellationToken);
        await RegisterExisting(builderContext, db.TaxonomyCodes, cancellationToken);
        await RegisterExisting(builderContext, db.EPcrVendors, cancellationToken);
        await RegisterExisting(builderContext, db.VehicleTypes, cancellationToken);
        await RegisterExisting(builderContext, db.ChargeCategories, cancellationToken);
        await RegisterExisting(builderContext, db.ParentPayorOrganizations, cancellationToken);
        await RegisterExisting(builderContext, db.CollectionAgencies, cancellationToken);
        await RegisterExisting(builderContext, db.Clearinghouses, cancellationToken);
        await RegisterExisting(builderContext, db.SubmissionTypes, cancellationToken);
        await RegisterExisting(builderContext, db.RemarkCodes, cancellationToken);
        await RegisterExisting(builderContext, db.HcpcsCodes, cancellationToken);
        await RegisterExisting(builderContext, db.Diagnoses, cancellationToken);
        await RegisterExisting(builderContext, db.Charges, cancellationToken);
        await RegisterExisting(builderContext, db.Payors, cancellationToken);
        await RegisterExisting(builderContext, db.PayorClearinghouses, cancellationToken);
        await RegisterExisting(builderContext, db.ChargePayorSettings, cancellationToken);
        await RegisterExisting(builderContext, db.Credits, cancellationToken);
    }

    private static async Task RegisterExisting<TEntity>(
        BuilderContext builderContext,
        IQueryable<TEntity> query,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        foreach (var entity in await query.ToListAsync(cancellationToken))
        {
            builderContext.Register(entity);
        }
    }
}