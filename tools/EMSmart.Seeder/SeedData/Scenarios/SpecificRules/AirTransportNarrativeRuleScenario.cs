using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

/// <summary>
/// Seeds Medi-Cal air-transport encounters with complete and missing GPS coordinates.
/// </summary>
public sealed class AirTransportNarrativeRuleScenario : ScenarioBase, ISeedScenario
{
    private const string SeedIdentityPrefix = "SEED-ATR-";
    private const string PayorName = "CA MEDICAID - MEDI-CAL";
    private const string ProviderName = "Seeder Air Transport Provider";
    private const string Hcpcs = "A0435";
    private const string ChargeDescription = "Seeder Air Mileage";
    private const string NoteCategoryName = "Billing Rules - LCD/PBV";

    private string? _runKey;
    private bool _upsertByEncounterNumber;

    public AirTransportNarrativeRuleScenario(BuilderContext context) : base(context)
    {
    }

    protected override string ScenarioName => "Air Transport Narrative Rule";

    protected override async Task ExecuteCore()
    {
        var provider = await GetOrCreateProviderAsync();
        var payor = await GetOrCreatePayorAsync();
        var charge = await GetOrCreateChargeAsync();
        var accountingPeriod = await GetOrCreateAccountingPeriodAsync(provider);
        var workflow = await GetOrCreateWorkflowAsync();
        await GetOrCreateNoteCategoryAsync();

        await CreateEncounterAsync(provider, payor, charge, accountingPeriod, workflow, "001", includeCoordinates: true);
        await CreateEncounterAsync(provider, payor, charge, accountingPeriod, workflow, "002", includeCoordinates: false);
    }

    private async Task CreateEncounterAsync(
        Provider provider,
        Payor payor,
        Charge charge,
        AccountingPeriod accountingPeriod,
        TrackStepConfiguration workflow,
        string suffix,
        bool includeCoordinates)
    {
        var seedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity(
            $"{SeedIdentityPrefix}{_runKey ?? _context.Seed?.ToString() ?? "default"}-{suffix}");

        if (_upsertByEncounterNumber)
        {
            var existing = await _context.DbContext.Encounters.FirstOrDefaultAsync(
                encounter => (encounter.LegacySystem == EncounterNumberGenerator.SeedLegacySystem || encounter.LegacySystem == null)
                    && encounter.LegacyAccountId == seedIdentity,
                _context.CancellationToken);
            if (existing is not null)
            {
                existing.LegacySystem = null;
                await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
                _context.Register(existing);
                _context.RecordEncounterProcessed(created: false);
                Console.WriteLine($"  ↻ Reusing air-transport encounter: {existing.EncounterNumber}");
                return;
            }
        }

        var patient = await new PatientBuilder(_context)
            .WithCoverages(coverage => coverage.WithPayor(payor).WithOrder(1))
            .Build();

        // This scenario must pass UI approval, not just a direct worker trigger.
        patient.ResponsiblePartyRelationship = ResponsiblePartyRelationship.Self;
        patient.ResponsiblePartyFirstName = patient.FirstName;
        patient.ResponsiblePartyLastName = patient.LastName;
        patient.ResponsiblePartyBirthDate = patient.BirthDate;
        patient.ResponsiblePartyGender = patient.Gender;
        patient.ResponsiblePartyAddress1 = patient.ResidenceAddress1;
        patient.ResponsiblePartyCity = patient.ResidenceCity;
        patient.ResponsiblePartyState = patient.ResidenceState;
        patient.ResponsiblePartyZipCode = patient.ResidenceZipCode;
        var coverage = patient.PatientCoverages!.Single();
        coverage.PatientRelationToSubscriber = PatientRelationToSubscriber.Self;
        coverage.FirstName = patient.FirstName;
        coverage.LastName = patient.LastName;
        coverage.BirthDate = patient.BirthDate;
        coverage.Gender = patient.Gender;
        coverage.Address1 = patient.ResidenceAddress1;
        coverage.City = patient.ResidenceCity;
        coverage.State = patient.ResidenceState;
        coverage.ZipCode = patient.ResidenceZipCode;
        coverage.PayorTypeId = payor.PayorTypeId;

        var originAddress = includeCoordinates ? "100 Synthetic Takeoff Way" : "UNKNOWN Takeoff Way";
        var destinationAddress = includeCoordinates ? "200 Synthetic Landing Way" : "UNKNOWN Landing Way";
        var encounter = await new EncounterBuilder(_context)
            .WithProvider(provider)
            .WithPatient(patient)
            .WithPrimaryPayor(payor)
            .WithTrack(workflow.Track!)
            .WithStep(workflow.Step!)
            .WithOriginLocation(await GetOrCreateLocationAsync(includeCoordinates ? "Takeoff" : "Takeoff Missing GPS", originAddress))
            .WithDestinationLocation(await GetOrCreateLocationAsync(includeCoordinates ? "Landing" : "Landing Missing GPS", destinationAddress))
            .WithStatus(EncounterStatus.Pending)
            .WithDiagnoses(1)
            .WithSeedIdentity(seedIdentity, native: true)
            .Build();

        encounter.OriginLatitude = includeCoordinates ? 38.57125m : null;
        encounter.OriginLongitude = includeCoordinates ? -121.49695m : null;
        encounter.DestinationLatitude = includeCoordinates ? 38.55356667m : null;
        encounter.DestinationLongitude = includeCoordinates ? -121.44271667m : null;
        encounter.OriginAddress1 = originAddress;
        encounter.OriginCity = "Sacramento";
        encounter.OriginState = UsStateCode.CA;
        encounter.OriginZipCode = "95814-1234";
        encounter.DestinationAddress1 = destinationAddress;
        encounter.DestinationCity = "Sacramento";
        encounter.DestinationState = UsStateCode.CA;
        encounter.DestinationZipCode = "95814-1234";
        encounter.LoadedMileage = 20m;
        encounter.TotalMileage = 25m;
        encounter.TransportReason = TransportReason.A;
        encounter.SignatureType = SignatureType.Release_Assign;
        encounter.IsAssignmentAccepted = true;
        await _context.DbContext.SaveChangesAsync(_context.CancellationToken);

        await new EncounterPayorBuilder(_context)
            .WithEncounter(encounter)
            .WithPayor(payor)
            .WithOrder(1)
            .Build();

        var transaction = await new EncounterTransactionBuilder(_context)
            .WithEncounter(encounter)
            .WithSequence(1)
            .WithAccountingPeriod(accountingPeriod)
            .WithCategory(EncounterTransactionCategory.Manual)
            .AsPostedCharge(10000)
            .Build();

        var chargeAttribute = await new EncounterTransactionChargeAttributeBuilder(_context)
            .WithTransaction(transaction)
            .WithCharge(charge)
            .WithHcpcs(Hcpcs)
            .WithQuantity(1)
            .Build();
        chargeAttribute.UnitPrice = 10000;
        await _context.DbContext.SaveChangesAsync(_context.CancellationToken);

        _context.RecordEncounterProcessed(created: true);
        Console.WriteLine(includeCoordinates
            ? $"  ✓ Air-transport encounter with GPS ready: {encounter.EncounterNumber}"
            : $"  ✓ Air-transport encounter missing GPS ready: {encounter.EncounterNumber}");
        Console.WriteLine("    → Approve the encounter to run NarrativeChargeRule.");
    }

    private async Task<TrackStepConfiguration> GetOrCreateWorkflowAsync()
    {
        // The UI clears tracks without steps, which prevents approval even when the encounter has a TrackId.
        const string name = "Seeder Air Transport";
        var track = await _context.GetOrCreateSingle<Track>(
            item => item.Name == name,
            item => item.Name == name,
            async () => await new TrackBuilder(_context).WithName(name).WithType(TrackType.Internal_Workflow).Build());
        var step = await _context.GetOrCreateSingle<Step>(
            item => item.Name == name,
            item => item.Name == name,
            async () => await new StepBuilder(_context).WithName(name).Build());
        var configuration = await _context.DbContext.TrackStepConfigurations.SingleOrDefaultAsync(
            item => item.TrackId == track.Id && item.StepId == step.Id, _context.CancellationToken);
        if (configuration is null)
        {
            configuration = new TrackStepConfiguration { Track = track, Step = step, Order = 1, AfterNumberOfDays = 0 };
            _context.DbContext.TrackStepConfigurations.Add(configuration);
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
        }
        return configuration;
    }

    private async Task<Provider> GetOrCreateProviderAsync()
    {
        var provider = await _context.GetOrCreateSingle<Provider>(
            candidate => candidate.DisplayName == ProviderName,
            candidate => candidate.DisplayName == ProviderName,
            async () => await new ProviderBuilder(_context)
                .WithLegalName(ProviderName)
                .WithDisplayName(ProviderName)
                .WithState(UsStateCode.CA)
                .WithBillingRulesEnabled()
                .Build());

        if (!provider.IsCapturingGpsCoordinates || provider.IsAcceptingMileageOnlyCharges != true)
        {
            provider.IsCapturingGpsCoordinates = true;
            provider.IsAcceptingMileageOnlyCharges = true;
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
        }

        return provider;
    }

    private async Task<Location> GetOrCreateLocationAsync(string label, string address)
    {
        var name = $"Seeder Air Transport {label}";
        var result = await _context.GetOrCreateSingle<Location>(
            location => location.Name == name,
            location => location.Name == name,
            async () =>
            {
                var location = await new LocationBuilder(_context).WithName(name).Build();
                location.PhysicalAddress1 = address;
                location.PhysicalCity = "Sacramento";
                location.PhysicalState = UsStateCode.CA;
                location.PhysicalZipCode = "95814-1234";
                await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
                return location;
            });
        result.PhysicalZipCode = "95814-1234";
        return result;
    }

    private async Task<Payor> GetOrCreatePayorAsync()
    {
        return await _context.GetOrCreateSingle<Payor>(
            payor => payor.InternalName == PayorName,
            payor => payor.InternalName == PayorName,
            async () => await new PayorBuilder(_context)
                .WithInternalName(PayorName)
                .WithExternalName(PayorName)
                .Build());
    }

    private async Task<Charge> GetOrCreateChargeAsync()
    {
        var hcpcs = await _context.GetOrCreateSingle<HcpcsCode>(
            code => code.Code == Hcpcs,
            code => code.Code == Hcpcs,
            async () => await new HcpcsCodeBuilder(_context)
                .WithCode(Hcpcs)
                .WithDescription("Fixed wing air mileage")
                .Build());

        return await _context.GetOrCreateSingle<Charge>(
            charge => charge.GeneralDescription == ChargeDescription,
            charge => charge.GeneralDescription == ChargeDescription,
            async () =>
            {
                var charge = await new ChargeBuilder(_context)
                    .WithDescription(ChargeDescription)
                    .Build();
                charge.HcpcsCodeId = hcpcs.Id;
                charge.HcpcsCode = hcpcs;
                charge.SystemCode = ChargeSystemCode.Mileage;
                await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
                return charge;
            });
    }

    private async Task<AccountingPeriod> GetOrCreateAccountingPeriodAsync(Provider provider)
    {
        return await _context.GetOrCreateSingle<AccountingPeriod>(
            period => period.ProviderId == provider.Id && period.IsOpen == true,
            period => period.ProviderId == provider.Id && period.IsOpen == true,
            async () => await new AccountingPeriodBuilder(_context)
                .WithProvider(provider)
                .Open()
                .Build());
    }

    private async Task<EncounterNoteCategory> GetOrCreateNoteCategoryAsync()
    {
        return await _context.GetOrCreateSingle<EncounterNoteCategory>(
            category => category.Name == NoteCategoryName,
            category => category.Name == NoteCategoryName,
            async () => await new EncounterNoteCategoryBuilder(_context)
                .WithName(NoteCategoryName)
                .WithType(EncounterNoteCategoryType.Encounter_Note)
                .Enable()
                .DisableAcceptingResponses()
                .Build());
    }

    private static SeedScenarioDescriptor Descriptor => SeedScenarioMetadata.Get("air-transport-narrative-rule");

    string ISeedScenario.Name => Descriptor.Name;

    string ISeedScenario.Description => Descriptor.Description;

    IReadOnlyList<SeedParameterDefinition> ISeedScenario.Parameters => Descriptor.Parameters;

    IReadOnlyList<string> ISeedScenario.SupportedModes => Descriptor.SupportedModes;

    bool ISeedScenario.CanCleanup => true;

    async Task<SeedRunReport> ISeedScenario.RunAsync(
        SeedRunContext context,
        CancellationToken cancellationToken)
    {
        return await SeedScenarioExecution.RunAsync("air-transport-narrative-rule", context, async () =>
        {
            if (context.Mode == SeedRunMode.ResetScenario)
            {
                await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(
                    context.BuilderContext,
                    SeedIdentityPrefix,
                    cancellationToken,
                    includeNative: true);
            }

            await BasicDataHelper.EnsureAsync(context, cancellationToken);

            _runKey = context.Mode == SeedRunMode.Append
                ? context.RunKey
                : context.FakerSeed.ToString();
            _upsertByEncounterNumber = context.Mode != SeedRunMode.Append;
            await Execute();
        });
    }

    async Task ISeedScenario.CleanupAsync(
        SeedRunContext context,
        CancellationToken cancellationToken)
    {
        await ScenarioCleanupHelper.CleanupEncountersBySeedIdentityPrefixAsync(
            context.BuilderContext,
            SeedIdentityPrefix,
            cancellationToken,
            includeNative: true);
    }
}
