using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;

/// <summary>
/// Resolves all entity dependencies required for encounter creation.
/// Uses GetOrCreateSingle pattern to ensure idempotency and support both
/// standalone usage and integration with existing scenarios.
/// </summary>
public class DependencyResolver
{
    private static readonly UsStateCode[] GeographicStates =
    {
        UsStateCode.NC,
        UsStateCode.TX,
        UsStateCode.FL,
        UsStateCode.GA,
        UsStateCode.IL,
        UsStateCode.CA,
        UsStateCode.NY,
        UsStateCode.OH,
        UsStateCode.AZ,
        UsStateCode.MN
    };

    private readonly BuilderContext _context;
    private readonly bool _useReferenceData;
    private readonly bool _geographicDistribution;
    private readonly HashSet<int> _providersWithVerifiedAccountingPeriods = [];
    private readonly Dictionary<int, Track> _tracksByPayorId = [];
    private readonly Dictionary<int, Step?> _stepsByTrackId = [];
    private int _serviceStateCursor;

    public DependencyResolver(
        BuilderContext context,
        bool useReferenceData = false,
        bool geographicDistribution = false)
    {
        _context = context;
        _useReferenceData = useReferenceData;
        _geographicDistribution = geographicDistribution;
    }

    /// <summary>
    /// Resolves all dependencies required for an encounter based on the profile.
    /// </summary>
    /// <param name="profile">The encounter profile to configure dependencies for.</param>
    /// <returns>Container with all resolved dependencies.</returns>
    public async Task<EncounterDependencies> ResolveEncounterDependencies(EncounterProfile profile = EncounterProfile.RoutineBls, SeedAgeBand? ageBand = null)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        var serviceState = ResolveServiceState();
        var provider = await ResolveProvider(serviceState);
        var levelOfService = await ResolveLevelOfService(profile);
        var responseType = await ResolveResponseType(profile);
        var primaryPayor = await ResolvePrimaryPayor(profile, serviceState);
        var track = await ResolveTrack(primaryPayor);
        var step = await ResolveStep(track);

        // Resolve patient with coverage after the primary payor is known so coverage matches billing payor.
        var patient = await ResolvePatient(profile, serviceState, primaryPayor, ageBand);

        // Resolve locations
        var originLocation = await ResolveLocation("Origin");
        var destinationLocation = await ResolveLocation("Destination");

        return new EncounterDependencies
        {
            Provider = provider,
            Patient = patient,
            PrimaryPayor = primaryPayor,
            OriginLocation = originLocation,
            DestinationLocation = destinationLocation,
            Track = track,
            Step = step,
            LevelOfService = levelOfService,
            ResponseType = responseType,
            ServiceState = serviceState
        };
    }

    private UsStateCode? ResolveServiceState()
    {
        if (!_useReferenceData || !_geographicDistribution)
        {
            return null;
        }

        var state = GeographicStates[_serviceStateCursor % GeographicStates.Length];
        _serviceStateCursor++;
        return state;
    }

    /// <summary>
    /// Resolves or creates a provider with billing rules enabled.
    /// </summary>
    private async Task<Provider> ResolveProvider(UsStateCode? serviceState)
    {
        if (serviceState.HasValue)
        {
            var providerName = $"Seeder EMS Provider {serviceState.Value}";
            var provider = await _context.GetOrCreateSingle<Provider>(
                p => p.DisplayName == providerName,
                p => p.DisplayName == providerName,
                async () =>
                {
                    var providerBuilder = new ProviderBuilder(_context)
                        .Apply911ProviderDefaults()
                        .WithLegalName(providerName)
                        .WithDisplayName(providerName)
                        .WithState(serviceState.Value);

                    var createdProvider = await providerBuilder.Build();
                    await providerBuilder.WithOpenAccountingPeriod();
                    return createdProvider;
                });

            await EnsureAccountingPeriod(provider);

            return provider;
        }

        var defaultProvider = await _context.GetOrCreateSingle<Provider>(
            p => p.DisplayName != null && (p.DisplayName.Contains("EMS") || p.Status == ProviderStatus.Active),
            p => p.Status == ProviderStatus.Active,
            async () =>
            {
                var providerBuilder = new ProviderBuilder(_context)
                    .Apply911ProviderDefaults()
                    .WithLegalName($"Test EMS Provider {_context.Faker.Random.Number(100, 999)}");

                var provider = await providerBuilder.Build();

                // Add open accounting period for billing
                await providerBuilder.WithOpenAccountingPeriod();

                return provider;
            });
        await EnsureAccountingPeriod(defaultProvider);
        return defaultProvider;
    }

    private async Task EnsureAccountingPeriod(Provider provider)
    {
        if (!_providersWithVerifiedAccountingPeriods.Add(provider.Id))
        {
            return;
        }

        if (!await _context.DbContext.AccountingPeriods.AnyAsync(ap => ap.ProviderId == provider.Id, _context.CancellationToken))
        {
            var accountingPeriod = new AccountingPeriod
            {
                ProviderId = provider.Id,
                Name = $"{DateTime.UtcNow:yyyyMM}",
                StartDate = DateTime.UtcNow.AddMonths(-1).SetKindUnspecified(),
                EndDate = DateTime.UtcNow.AddMonths(1).SetKindUnspecified(),
                IsOpen = true
            };
            _context.DbContext.AccountingPeriods.Add(accountingPeriod);
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
            _context.Register(accountingPeriod);
        }
    }

    /// <summary>
    /// Resolves or creates a patient based on the encounter profile.
    /// </summary>
    private async Task<Patient> ResolvePatient(EncounterProfile profile, UsStateCode? serviceState, Payor primaryPayor, SeedAgeBand? ageBand)
    {
        if (!_useReferenceData)
        {
            return await ResolveLegacyPatient(profile, ageBand);
        }

        var patientBuilder = new PatientBuilder(_context);
        ApplyReferencePatientProfile(patientBuilder, profile, serviceState ?? UsStateCode.NC, ageBand);
        var patient = await patientBuilder.Build();

        await AddPatientCoverage(patient, profile, primaryPayor, serviceState);
        return patient;
    }

    private async Task<Patient> ResolveLegacyPatient(EncounterProfile profile, SeedAgeBand? ageBand)
    {
        // Always create a new patient for each encounter to avoid data conflicts.
        var patientBuilder = new PatientBuilder(_context);

        // Explicit planned bands take precedence for realistic populations. Without a band,
        // retain the legacy profile behavior unchanged for the other mix strategies.
        if (ageBand is { } band)
        {
            patientBuilder = band switch
            {
                SeedAgeBand.Infant => patientBuilder.ApplyInfantProfile(),
                SeedAgeBand.Pediatric => patientBuilder.ApplyPediatricProfile(),
                SeedAgeBand.Geriatric => patientBuilder.ApplyGeriatricProfile(),
                SeedAgeBand.Adult => _context.Random.Next(2) == 0
                    ? patientBuilder.ApplyYoungAdultProfile()
                    : patientBuilder.ApplyMiddleAgedProfile(),
                _ => patientBuilder.ApplyRandomAdultProfile()
            };
        }
        else
        {
            patientBuilder = profile switch
            {
                EncounterProfile.Pediatric => patientBuilder.ApplyPediatricProfile(),
                EncounterProfile.CardiacEmergency => patientBuilder.ApplyGeriatricProfile(),
                EncounterProfile.InterfacilityTransfer => patientBuilder.ApplyGeriatricProfile(),
                _ => patientBuilder.ApplyRandomAdultProfile()
            };
        }

        var patient = await patientBuilder.Build();

        // Add the same coverage pattern the original resolver used.
        await AddLegacyPatientCoverage(patient, profile);
        return patient;
    }

    private void ApplyReferencePatientProfile(PatientBuilder patientBuilder, EncounterProfile profile, UsStateCode state, SeedAgeBand? explicitAgeBand = null)
    {
        if (explicitAgeBand is { } band)
        {
            switch (band)
            {
                case SeedAgeBand.Infant:
                    patientBuilder.ApplyInfantProfile(state);
                    return;
                case SeedAgeBand.Pediatric:
                    patientBuilder.ApplyPediatricProfile(state);
                    return;
                case SeedAgeBand.Geriatric:
                    patientBuilder.ApplyGeriatricProfile(state);
                    return;
                case SeedAgeBand.Adult:
                    if (_context.Random.Next(2) == 0)
                    {
                        patientBuilder.ApplyYoungAdultProfile(state);
                    }
                    else
                    {
                        patientBuilder.ApplyMiddleAgedProfile(state);
                    }

                    return;
            }
        }
        switch (profile)
        {
            case EncounterProfile.Pediatric:
                if (_context.Random.Next(100) < 25)
                {
                    patientBuilder.ApplyInfantProfile(state);
                }
                else
                {
                    patientBuilder.ApplyPediatricProfile(state);
                }
                break;
            case EncounterProfile.CardiacEmergency:
            case EncounterProfile.InterfacilityTransfer:
                patientBuilder.ApplyGeriatricProfile(state);
                break;
            case EncounterProfile.RespiratoryEmergency:
            case EncounterProfile.NeurologicalEmergency:
                if (_context.Random.Next(100) < 10)
                {
                    patientBuilder.ApplyGeriatricProfile(state);
                }
                else
                {
                    patientBuilder.ApplyMiddleAgedProfile(state);
                }
                break;
            case EncounterProfile.TraumaAls:
                if (_context.Random.Next(100) < 20)
                {
                    patientBuilder.ApplyPediatricProfile(state);
                }
                else
                {
                    patientBuilder.ApplyRandomAdultProfile(state);
                }
                break;
            default:
                ApplyWeightedPopulationProfile(patientBuilder, state);
                break;
        }
    }

    private void ApplyWeightedPopulationProfile(PatientBuilder patientBuilder, UsStateCode state)
    {
        var roll = _context.Random.Next(100);
        if (roll < 5)
        {
            patientBuilder.ApplyInfantProfile(state);
        }
        else if (roll < 20)
        {
            patientBuilder.ApplyPediatricProfile(state);
        }
        else if (roll < 80)
        {
            if (_context.Random.Next(100) < 55)
            {
                patientBuilder.ApplyMiddleAgedProfile(state);
            }
            else
            {
                patientBuilder.ApplyYoungAdultProfile(state);
            }
        }
        else
        {
            patientBuilder.ApplyGeriatricProfile(state);
        }
    }

    /// <summary>
    /// Adds appropriate insurance coverage based on the encounter profile.
    /// </summary>
    private async Task AddPatientCoverage(Patient patient, EncounterProfile profile, Payor primaryPayor, UsStateCode? serviceState)
    {
        await new PatientCoverageBuilder(_context)
            .WithPatient(patient)
            .WithPayor(primaryPayor)
            .WithOrder(1)
            .Build();

        if (profile is EncounterProfile.CardiacEmergency or EncounterProfile.InterfacilityTransfer
            && _context.Random.Next(100) < 20)
        {
            var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(_context, serviceState);
            if (medicaid.Id != primaryPayor.Id)
            {
                await new PatientCoverageBuilder(_context)
                    .WithPatient(patient)
                    .WithPayor(medicaid)
                    .WithOrder(2)
                    .Build();
            }
        }
    }

    private async Task AddLegacyPatientCoverage(Patient patient, EncounterProfile profile)
    {
        // Determine appropriate payor based on profile
        var payorName = profile switch
        {
            EncounterProfile.Pediatric => "MEDICAID",
            EncounterProfile.CardiacEmergency => "MEDICARE",
            EncounterProfile.InterfacilityTransfer => "MEDICARE",
            _ => _context.Faker.PickRandom("MEDICARE", "MEDICAID", "BILL PATIENT")
        };

        var payor = await _context.GetOrCreateSingle<Payor>(
            p => p.InternalName == payorName,
            p => p.InternalName == payorName,
            async () => await new PayorBuilder(_context)
                .WithInternalName(payorName)
                .WithExternalName(payorName == "BILL PATIENT" ? "Bill Patient" : payorName)
                .Build());

        await new PatientCoverageBuilder(_context)
            .WithPatient(patient)
            .WithPayor(payor)
            .WithOrder(1)
            .Build();
    }

    /// <summary>
    /// Resolves or creates the primary payor.
    /// </summary>
    private async Task<Payor> ResolvePrimaryPayor(EncounterProfile profile, UsStateCode? serviceState)
    {
        if (!_useReferenceData)
        {
            return await _context.GetOrCreateSingle<Payor>(
                p => p.InternalName == "MEDICARE",
                p => p.InternalName == "MEDICARE",
                async () => await new PayorBuilder(_context)
                    .WithInternalName("MEDICARE")
                    .WithExternalName("Medicare")
                    .Build());
        }

        return profile switch
        {
            EncounterProfile.Pediatric => await BasicDataHelper.GetOrCreateMedicaidPayor(_context, serviceState),
            EncounterProfile.CardiacEmergency => await BasicDataHelper.GetOrCreateMedicarePayor(_context, serviceState),
            EncounterProfile.InterfacilityTransfer => await BasicDataHelper.GetOrCreateMedicarePayor(_context, serviceState),
            EncounterProfile.RoutineBls => await ResolveAdultReferencePayor(serviceState),
            EncounterProfile.TraumaAls => await ResolveMixedReferencePayor(serviceState),
            EncounterProfile.RespiratoryEmergency => await ResolveMixedReferencePayor(serviceState),
            EncounterProfile.NeurologicalEmergency => await ResolveMixedReferencePayor(serviceState),
            _ => await BasicDataHelper.GetOrCreateMedicarePayor(_context, serviceState)
        };
    }

    private async Task<Payor> ResolveAdultReferencePayor(UsStateCode? serviceState)
    {
        var roll = _context.Random.Next(100);
        if (roll < 50)
        {
            return await BasicDataHelper.GetOrCreateCommercialPayor(_context);
        }

        if (roll < 75)
        {
            return await BasicDataHelper.GetOrCreateMedicaidPayor(_context, serviceState);
        }

        if (roll < 90)
        {
            return await BasicDataHelper.GetOrCreateSelfPayPayor(_context);
        }

        return await BasicDataHelper.GetOrCreateMedicarePayor(_context, serviceState);
    }

    private async Task<Payor> ResolveMixedReferencePayor(UsStateCode? serviceState)
    {
        var roll = _context.Random.Next(100);
        if (roll < 40)
        {
            return await BasicDataHelper.GetOrCreateCommercialPayor(_context);
        }

        if (roll < 70)
        {
            return await BasicDataHelper.GetOrCreateMedicaidPayor(_context, serviceState);
        }

        return await BasicDataHelper.GetOrCreateMedicarePayor(_context, serviceState);
    }

    /// <summary>
    /// Resolves or creates a location with the specified type description.
    /// </summary>
    private async Task<Location> ResolveLocation(string typeDescription)
    {
        var locationName = $"{typeDescription} Location {_context.Faker.Random.Number(100, 999)}";

        return await _context.GetOrCreateSingle<Location>(
            l => l.Name != null && l.Name.Contains(typeDescription),
            l => l.Name != null && l.Name.Contains(typeDescription),
            async () => await new LocationBuilder(_context)
                .WithName(locationName)
                .Build());
    }

    /// <summary>
    /// Resolves or creates a track (workflow).
    /// </summary>
    private async Task<Track> ResolveTrack(Payor primaryPayor)
    {
        if (_tracksByPayorId.TryGetValue(primaryPayor.Id, out var cachedTrack))
        {
            return cachedTrack;
        }

        Track track;
        if (_useReferenceData && primaryPayor.PrimaryProfessionalTrackId.HasValue)
        {
            var referencedTrack = _context.GetCreated<Track>()
                .FirstOrDefault(t => t.Id == primaryPayor.PrimaryProfessionalTrackId.Value)
                ?? await _context.DbContext.Tracks.FirstOrDefaultAsync(t => t.Id == primaryPayor.PrimaryProfessionalTrackId.Value, _context.CancellationToken);

            if (referencedTrack is not null)
            {
                _context.Register(referencedTrack);
                _tracksByPayorId[primaryPayor.Id] = referencedTrack;
                return referencedTrack;
            }
        }

        track = await _context.GetOrCreateSingle<Track>(
            t => t.Name == "Standard Track",
            t => t.Name == "Standard Track",
            async () => await new TrackBuilder(_context)
                .WithName("Standard Track")
                .Enable()
                .Build());
        _tracksByPayorId[primaryPayor.Id] = track;
        return track;
    }

    /// <summary>
    /// Resolves or creates a workflow step.
    /// </summary>
    private async Task<Step> ResolveStep(Track? track)
    {
        if (track is not null && _stepsByTrackId.TryGetValue(track.Id, out var cachedStep) && cachedStep is not null)
        {
            return cachedStep;
        }

        if (_useReferenceData && track is not null)
        {
            var firstTrackStep = await _context.DbContext.TrackStepConfigurations
                .Where(tsc => tsc.TrackId == track.Id && tsc.StepId != null)
                .OrderBy(tsc => tsc.Order)
                .FirstOrDefaultAsync(_context.CancellationToken);

            if (firstTrackStep?.StepId is int stepId)
            {
                var step = _context.GetCreated<Step>().FirstOrDefault(s => s.Id == stepId)
                    ?? await _context.DbContext.Steps.FirstOrDefaultAsync(s => s.Id == stepId, _context.CancellationToken);
                if (step is not null)
                {
                    _context.Register(step);
                    _stepsByTrackId[track.Id] = step;
                    return step;
                }
            }
        }

        var fallbackStep = await _context.GetOrCreateSingle<Step>(
            s => s.Name == "Ready to Bill",
            s => s.Name == "Ready to Bill",
            async () => await new StepBuilder(_context)
                .WithName("Ready to Bill")
                .Build());
        if (track is not null)
        {
            _stepsByTrackId[track.Id] = fallbackStep;
        }

        return fallbackStep;
    }

    /// <summary>
    /// Resolves or creates the appropriate level of service based on profile.
    /// </summary>
    private async Task<LevelOfService> ResolveLevelOfService(EncounterProfile profile)
    {
        var losName = profile switch
        {
            EncounterProfile.RoutineBls => "BLS",
            EncounterProfile.InterfacilityTransfer => "BLS",
            _ => "ALS" // Most emergencies are ALS
        };

        return await _context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == losName,
            l => l.Name == losName,
            async () => await new LevelOfServiceBuilder(_context)
                .WithName(losName)
                .Enable()
                .Build());
    }

    /// <summary>
    /// Resolves or creates the appropriate response type based on profile.
    /// </summary>
    private async Task<ResponseType> ResolveResponseType(EncounterProfile profile)
    {
        var isEmergency = profile switch
        {
            EncounterProfile.RoutineBls => false,
            EncounterProfile.InterfacilityTransfer => false,
            _ => true // Most other scenarios are emergencies
        };

        var name = isEmergency ? "Emergency" : "Non-Emergency";
        var category = isEmergency ? ResponseTypeCategory.Emergent : ResponseTypeCategory.Non_Emergent;

        return await _context.GetOrCreateSingle<ResponseType>(
            r => r.Name == name,
            r => r.Name == name,
            async () => await new ResponseTypeBuilder(_context)
                .WithName(name)
                .WithCategory(category)
                .Build());
    }
}