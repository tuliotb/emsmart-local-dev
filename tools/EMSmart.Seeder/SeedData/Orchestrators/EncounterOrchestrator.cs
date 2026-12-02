using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;

/// <summary>
/// High-level orchestrator for creating realistic encounters with all dependencies.
/// Provides simple one-line methods to create complete encounters with diagnoses,
/// charges, treatments, and other related entities.
/// </summary>
/// <remarks>
/// The orchestrator uses DependencyResolver to automatically create all required
/// entities and applies profile-specific presets for realistic data generation.
///
/// Usage examples:
/// <code>
/// // Create a single realistic encounter
/// var orchestrator = new EncounterOrchestrator(context);
/// var encounter = await orchestrator.CreateRealisticEncounter(EncounterProfile.CardiacEmergency);
///
/// // Create a batch of encounters with realistic distribution
/// var encounters = await orchestrator.CreateEncounterSet(50, EncounterMixStrategy.Realistic);
/// </code>
/// </remarks>
public class EncounterOrchestrator
{
    private const int EncounterBatchSize = 25;
    private readonly BuilderContext _context;
    private readonly DependencyResolver _dependencyResolver;
    private readonly bool _useReferenceData;

    public EncounterOrchestrator(
        BuilderContext context,
        bool useReferenceData = false,
        bool geographicDistribution = false)
    {
        _context = context;
        _useReferenceData = useReferenceData;
        _dependencyResolver = new DependencyResolver(context, useReferenceData, geographicDistribution);
    }

    /// <summary>
    /// Creates a single realistic encounter with all dependencies resolved automatically.
    /// </summary>
    /// <param name="profile">The clinical profile to apply.</param>
    /// <param name="diagnosisCount">Number of diagnoses to add.</param>
    /// <param name="chargeCount">Number of charges to add.</param>
    /// <param name="withTreatments">Whether to add treatment notes.</param>
    /// <param name="withNotes">Whether to add encounter notes.</param>
    /// <returns>The created encounter with all related entities.</returns>
    public async Task<Encounter> CreateRealisticEncounter(
        EncounterProfile profile = EncounterProfile.RoutineBls,
        int diagnosisCount = 2,
        int chargeCount = 3,
        bool withTreatments = true,
        bool withNotes = true,
        string? seedIdentity = null, SeedAgeBand? ageBand = null)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        // Step 1: Resolve all dependencies for this profile
        var dependencies = await _dependencyResolver.ResolveEncounterDependencies(profile, ageBand);

        // Step 2: Create encounter with profile-specific defaults
        var encounterBuilder = new EncounterBuilder(_context)
            .WithProvider(dependencies.Provider)
            .WithPatient(dependencies.Patient)
            .WithPrimaryPayor(dependencies.PrimaryPayor)
            .WithLevelOfService(dependencies.LevelOfService)
            .WithResponseType(dependencies.ResponseType);

        if (dependencies.OriginLocation != null)
        {
            encounterBuilder.WithOriginLocation(dependencies.OriginLocation);
        }

        if (dependencies.DestinationLocation != null)
        {
            encounterBuilder.WithDestinationLocation(dependencies.DestinationLocation);
        }

        // Set track if available
        if (dependencies.Track != null)
        {
            encounterBuilder.WithTrack(dependencies.Track);
        }

        if (dependencies.Step != null)
        {
            encounterBuilder.WithStep(dependencies.Step);
        }

        // Step 3: Apply profile-specific preset
        encounterBuilder = await ApplyProfilePreset(encounterBuilder, profile);

        if (!string.IsNullOrWhiteSpace(seedIdentity))
        {
            encounterBuilder.WithSeedIdentity(seedIdentity);
        }

        // Step 4: Add diagnoses
        await AddDiagnoses(encounterBuilder, diagnosisCount, profile);

        // Step 5: Add charges
        AddCharges(encounterBuilder, chargeCount, profile);

        // Step 6: Add notes if requested
        if (withNotes)
        {
            AddNotes(encounterBuilder, profile);
        }

        // Step 7: Build and return
        var encounter = await encounterBuilder.Build();

        return encounter;
    }

    /// <summary>
    /// Creates a batch of diverse encounters using the specified mix strategy.
    /// </summary>
    /// <param name="count">Number of encounters to create.</param>
    /// <param name="mix">The distribution strategy for encounter types.</param>
    /// <returns>List of created encounters.</returns>
    public async Task<List<Encounter>> CreateEncounterSet(
        int count,
        EncounterMixStrategy mix = EncounterMixStrategy.Realistic,
        string? encounterNumberPrefix = null,
        bool upsertByEncounterNumber = false)
    {
        var encounters = new List<Encounter>();
        var createdCount = 0;
        var reusedCount = 0;
        var plan = mix == EncounterMixStrategy.Realistic ? GenerateRealisticPlan(count) : GenerateProfileMix(count, mix).Select(profile => (profile, (SeedAgeBand?)null)).ToList();
        var existingBySeedIdentity = new Dictionary<string, Encounter>(StringComparer.Ordinal);

        if (upsertByEncounterNumber && !string.IsNullOrWhiteSpace(encounterNumberPrefix))
        {
            var existingEncounters = await _context.DbContext.Encounters
                .Where(encounter => encounter.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                    && encounter.LegacyAccountId != null
                    && encounter.LegacyAccountId.StartsWith($"{encounterNumberPrefix}-"))
                .ToListAsync(_context.CancellationToken);

            foreach (var existing in existingEncounters)
            {
                if (!string.IsNullOrWhiteSpace(existing.LegacyAccountId))
                {
                    existingBySeedIdentity.TryAdd(existing.LegacyAccountId, existing);
                }
            }
        }

        Console.WriteLine($"  → Processing {count} encounters with {mix} mix strategy...");

        using var saveDeferral = _context.DeferSaveChangesFor<Encounter>();
        for (var i = 0; i < plan.Count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var (profile, ageBand) = plan[i];
            var seedIdentity = string.IsNullOrWhiteSpace(encounterNumberPrefix)
                ? null
                : EncounterNumberGenerator.NormalizeSeedIdentity($"{encounterNumberPrefix}-{i + 1:000}");

            if (upsertByEncounterNumber && seedIdentity is not null && existingBySeedIdentity.TryGetValue(seedIdentity, out var existing))
            {
                _context.Register(existing);
                encounters.Add(existing);
                reusedCount++;
                if (encounters.Count % 10 == 0)
                {
                    Console.WriteLine($"    ✓ Processed {encounters.Count}/{count} encounters ({createdCount} created, {reusedCount} reused)");
                }
                continue;
            }

            var encounter = await CreateRealisticEncounter(
                profile: profile,
                diagnosisCount: _context.Faker.Random.Int(1, 4),
                chargeCount: _context.Faker.Random.Int(2, 5),
                withTreatments: true,
                withNotes: true,
                seedIdentity: seedIdentity, ageBand: ageBand);

            encounters.Add(encounter);
            createdCount++;

            if (createdCount % EncounterBatchSize == 0)
            {
                await _context.FlushAsync();
            }

            if (encounters.Count % 10 == 0)
            {
                Console.WriteLine($"    ✓ Processed {encounters.Count}/{count} encounters ({createdCount} created, {reusedCount} reused)");
            }
        }

        if (createdCount % EncounterBatchSize != 0)
        {
            await _context.FlushAsync();
        }

        _context.AddMetric("EncountersRequested", count);
        _context.AddMetric("EncountersCreated", createdCount);
        _context.AddMetric("EncountersReused", reusedCount);
        Console.WriteLine($"  ✓ Processed {encounters.Count} encounters: {createdCount} created, {reusedCount} reused");
        return encounters;
    }

    /// <summary>
    /// Creates encounters for testing a specific billing rule scenario.
    /// </summary>
    /// <param name="count">Number of encounters to create.</param>
    /// <param name="profile">The specific profile to use for all encounters.</param>
    /// <returns>List of created encounters.</returns>
    public async Task<List<Encounter>> CreateTestEncounters(
        int count,
        EncounterProfile profile)
    {
        var encounters = new List<Encounter>();

        for (int i = 0; i < count; i++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            var encounter = await CreateRealisticEncounter(profile);
            encounters.Add(encounter);
        }

        return encounters;
    }

    #region Private Helpers

    /// <summary>
    /// Applies the appropriate preset to the encounter builder based on profile.
    /// </summary>
    private async Task<EncounterBuilder> ApplyProfilePreset(
        EncounterBuilder builder,
        EncounterProfile profile)
    {
        return profile switch
        {
            EncounterProfile.RoutineBls => await builder.ApplyRoutineTransport(),
            EncounterProfile.TraumaAls => await builder.ApplyTraumaScenario(),
            EncounterProfile.CardiacEmergency => await builder.ApplyCardiacEmergency(),
            EncounterProfile.InterfacilityTransfer => await builder.ApplyInterfacilityTransfer(),
            EncounterProfile.Pediatric => await builder.ApplyPediatricTransport(),
            EncounterProfile.RespiratoryEmergency => await builder.ApplyRespiratoryEmergency(),
            EncounterProfile.NeurologicalEmergency => await builder.ApplyNeurologicalEmergency(),
            _ => await builder.ApplyRoutineTransport()
        };
    }

    /// <summary>
    /// Adds diagnoses appropriate for the encounter profile.
    /// </summary>
    private async Task AddDiagnoses(
        EncounterBuilder builder,
        int count,
        EncounterProfile profile)
    {
        var diagnosisCodes = GetDiagnosisCodesForProfile(profile);
        var diagnosisConfigs = new List<Action<EncounterDiagnosisBuilder>>();

        if (_useReferenceData)
        {
            foreach (var diagnosis in PickReferenceDiagnoses(profile, diagnosisCodes, count))
            {
                var localDiagnosis = diagnosis;
                diagnosisConfigs.Add(d => d.WithDiagnosis(localDiagnosis));
            }
        }

        var remaining = count - diagnosisConfigs.Count;
        if (remaining > 0)
        {
            var selectedCodes = _context.Faker.PickRandom(
                diagnosisCodes,
                Math.Min(remaining, diagnosisCodes.Length)).ToArray();

            foreach (var code in selectedCodes)
            {
                var diagnosis = await _context.GetOrCreateSingle<Diagnosis>(
                    d => d.Icd10Code == code,
                    d => d.Icd10Code == code,
                    async () => await new DiagnosisBuilder(_context)
                        .WithIcd10Code(code)
                        .Build());

                diagnosisConfigs.Add(d => d.WithDiagnosis(diagnosis));
            }
        }

        if (diagnosisConfigs.Count > 0)
        {
            builder.WithDiagnoses(diagnosisConfigs.ToArray());
        }
    }

    private static string[] GetDiagnosisCodesForProfile(EncounterProfile profile)
    {
        return profile switch
        {
            EncounterProfile.CardiacEmergency => FakerConstants.CardiacIcd10Codes,
            EncounterProfile.TraumaAls => FakerConstants.TraumaIcd10Codes,
            EncounterProfile.Pediatric => FakerConstants.PediatricIcd10Codes,
            EncounterProfile.RespiratoryEmergency => FakerConstants.RespiratoryIcd10Codes,
            EncounterProfile.NeurologicalEmergency => FakerConstants.NeurologicalIcd10Codes,
            _ => FakerConstants.CommonIcd10Codes
        };
    }

    private IReadOnlyList<Diagnosis> PickReferenceDiagnoses(EncounterProfile profile, string[] diagnosisCodes, int count)
    {
        var activeMatches = PickWithoutReplacement(_context.GetFiltered<Diagnosis>(diagnosis =>
                !string.IsNullOrWhiteSpace(diagnosis.Icd10Code)
                && IsDiagnosisMatchForProfile(diagnosis.Icd10Code, diagnosisCodes, profile)
                && IsActiveDiagnosis(diagnosis)), count);

        if (activeMatches.Count >= count)
        {
            return activeMatches;
        }

        var selectedIds = activeMatches.Select(d => d.Id).ToHashSet();
        var fallbackMatches = PickWithoutReplacement(_context.GetFiltered<Diagnosis>(diagnosis =>
                !selectedIds.Contains(diagnosis.Id)
                && !string.IsNullOrWhiteSpace(diagnosis.Icd10Code)
                && IsActiveDiagnosis(diagnosis)), count - activeMatches.Count);

        activeMatches.AddRange(fallbackMatches);
        return activeMatches;
    }

    private static bool IsDiagnosisMatchForProfile(string icd10Code, string[] diagnosisCodes, EncounterProfile profile)
    {
        var normalizedCode = icd10Code.Trim().ToUpperInvariant();
        foreach (var desiredCode in diagnosisCodes)
        {
            var normalizedDesired = desiredCode.Trim().ToUpperInvariant();
            if (normalizedCode == normalizedDesired)
            {
                return true;
            }

            var family = normalizedDesired.Split('.')[0];
            if (family.Length >= 3 && normalizedCode.StartsWith(family, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return profile == EncounterProfile.TraumaAls
            && (normalizedCode.StartsWith("S", StringComparison.OrdinalIgnoreCase)
                || normalizedCode.StartsWith("T07", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsActiveDiagnosis(Diagnosis diagnosis)
    {
        return diagnosis.EffectiveUntilDate is null
            || diagnosis.EffectiveUntilDate.Value.Date >= DateTime.UtcNow.Date;
    }

    /// <summary>
    /// Adds charges to the encounter.
    /// </summary>
    private void AddCharges(EncounterBuilder builder, int count, EncounterProfile profile)
    {
        if (count <= 0)
        {
            return;
        }

        if (_useReferenceData)
        {
            var charges = PickReferenceCharges(profile, count);
            if (charges.Count > 0)
            {
                builder.WithCharges(charges
                    .Select<Charge, Action<EncounterTransactionChargeAttributeBuilder>>(charge => c => c.WithCharge(charge).WithQuantity(1))
                    .ToArray());
                return;
            }
        }

        builder.WithCharges(count);
    }

    private IReadOnlyList<Charge> PickReferenceCharges(EncounterProfile profile, int count)
    {
        var allCharges = _context.GetFiltered<Charge>(charge =>
                charge.IsEnabled != false
                && charge.HcpcsCodeId > 0
                && charge.ChargeTypeId > 0)
            .ToList();

        if (allCharges.Count == 0)
        {
            return Array.Empty<Charge>();
        }

        var preferred = allCharges.Where(charge => IsPreferredChargeForProfile(charge, profile)).ToList();
        var selected = PickWithoutReplacement(preferred, count);

        if (selected.Count < count)
        {
            var selectedIds = selected.Select(c => c.Id).ToHashSet();
            selected.AddRange(PickWithoutReplacement(allCharges.Where(charge => !selectedIds.Contains(charge.Id)).ToList(), count - selected.Count));
        }

        return selected;
    }

    internal static List<T> PickWithoutReplacement<T>(IReadOnlyList<T> source, int count, Random random)
    {
        var items = source.ToList();
        var selectionCount = Math.Min(Math.Max(count, 0), items.Count);
        for (var index = 0; index < selectionCount; index++)
        {
            var swapIndex = random.Next(index, items.Count);
            (items[index], items[swapIndex]) = (items[swapIndex], items[index]);
        }

        return items.Take(selectionCount).ToList();
    }

    private List<T> PickWithoutReplacement<T>(IReadOnlyList<T> source, int count) =>
        PickWithoutReplacement(source, count, _context.Random);

    private static bool IsPreferredChargeForProfile(Charge charge, EncounterProfile profile)
    {
        var description = $"{charge.GeneralDescription} {charge.BillingDescription}";
        return profile switch
        {
            EncounterProfile.RoutineBls or EncounterProfile.InterfacilityTransfer =>
                description.Contains("BLS", StringComparison.OrdinalIgnoreCase)
                || charge.SystemCode == ChargeSystemCode.Mileage,
            EncounterProfile.CardiacEmergency or EncounterProfile.RespiratoryEmergency or EncounterProfile.NeurologicalEmergency or EncounterProfile.TraumaAls =>
                description.Contains("ALS", StringComparison.OrdinalIgnoreCase)
                || charge.SystemCode == ChargeSystemCode.Base_Rate,
            EncounterProfile.Pediatric =>
                description.Contains("BLS", StringComparison.OrdinalIgnoreCase)
                || description.Contains("ALS", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    /// <summary>
    /// Adds notes appropriate for the encounter profile.
    /// </summary>
    private void AddNotes(EncounterBuilder builder, EncounterProfile profile)
    {
        var treatments = profile switch
        {
            EncounterProfile.CardiacEmergency => FakerConstants.CardiacTreatments,
            EncounterProfile.TraumaAls => FakerConstants.TraumaTreatments,
            EncounterProfile.Pediatric => FakerConstants.PediatricTreatments,
            EncounterProfile.RespiratoryEmergency => FakerConstants.RespiratoryTreatments,
            _ => FakerConstants.RoutineTreatments
        };

        // Add 2-3 treatment notes
        var selectedTreatments = _context.Faker.PickRandom(
            treatments,
            Math.Min(3, treatments.Length));

        var noteConfigs = selectedTreatments
            .Select<string, Action<EncounterNoteBuilder>>(t => n => n.WithNote(t))
            .ToArray();

        if (noteConfigs.Length > 0)
        {
            builder.WithNotes(noteConfigs);
        }
    }

    /// <summary>
    /// Generates a mix of encounter profiles based on the strategy.
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateProfileMix(int count, EncounterMixStrategy mix)
    {
        return mix switch
        {
            EncounterMixStrategy.Realistic => GenerateRealisticMix(count),
            EncounterMixStrategy.AllRoutine => Enumerable.Repeat(EncounterProfile.RoutineBls, count),
            EncounterMixStrategy.AllEmergency => GenerateEmergencyMix(count),
            EncounterMixStrategy.Diverse => GenerateDiverseMix(count),
            EncounterMixStrategy.CardiacFocus => GenerateCardiacFocusMix(count),
            EncounterMixStrategy.TraumaFocus => GenerateTraumaFocusMix(count),
            _ => GenerateRealisticMix(count)
        };
    }

    internal IReadOnlyList<(EncounterProfile Profile, SeedAgeBand? AgeBand)> GenerateRealisticPlan(int count)
    {
        return GenerateRealisticPlan(count, _context.Random)
            .Select(item => (item.Profile, (SeedAgeBand?)item.AgeBand))
            .ToList();
    }

    /// <summary>
    /// Builds a deterministic, database-free realistic population plan.
    /// </summary>
    internal static IReadOnlyList<(EncounterProfile Profile, SeedAgeBand AgeBand)> GenerateRealisticPlan(int count, Random random)
    {
        if (count <= 0)
        {
            return Array.Empty<(EncounterProfile, SeedAgeBand)>();
        }

        var profiles = BuildRealisticProfiles(count);
        var bands = AllocateBands(count);
        var mandatoryGeriatric = profiles.Count(profile => profile is EncounterProfile.CardiacEmergency or EncounterProfile.InterfacilityTransfer);
        RebalanceForMandatoryGeriatric(bands, mandatoryGeriatric);

        var plan = new (EncounterProfile Profile, SeedAgeBand AgeBand)[count];
        var assigned = new bool[count];

        Assign(EncounterProfile.CardiacEmergency, SeedAgeBand.Geriatric);
        Assign(EncounterProfile.InterfacilityTransfer, SeedAgeBand.Geriatric);
        Assign(EncounterProfile.TraumaAls, SeedAgeBand.Pediatric);
        Assign(EncounterProfile.RoutineBls, SeedAgeBand.Infant);
        Assign(EncounterProfile.RoutineBls, SeedAgeBand.Pediatric);
        Assign(EncounterProfile.RespiratoryEmergency, SeedAgeBand.Geriatric);
        Assign(EncounterProfile.NeurologicalEmergency, SeedAgeBand.Geriatric);
        Assign(EncounterProfile.RoutineBls, SeedAgeBand.Geriatric);

        for (var index = 0; index < count; index++)
        {
            if (!assigned[index])
            {
                plan[index] = (profiles[index], SeedAgeBand.Adult);
            }
        }

        for (var index = plan.Length - 1; index > 0; index--)
        {
            var swapIndex = random.Next(index + 1);
            (plan[index], plan[swapIndex]) = (plan[swapIndex], plan[index]);
        }

        return plan;

        void Assign(EncounterProfile profile, SeedAgeBand band)
        {
            for (var index = 0; index < count && bands[band] > 0; index++)
            {
                if (!assigned[index] && profiles[index] == profile)
                {
                    plan[index] = (profile, band);
                    assigned[index] = true;
                    bands[band]--;
                }
            }
        }
    }

    private static Dictionary<SeedAgeBand, int> AllocateBands(int count)
    {
        var weights = new[] { (SeedAgeBand.Geriatric, .20), (SeedAgeBand.Adult, .60), (SeedAgeBand.Pediatric, .15), (SeedAgeBand.Infant, .05) };
        return AllocateWeightedCounts(count, weights);
    }

    private static void RebalanceForMandatoryGeriatric(Dictionary<SeedAgeBand, int> bands, int mandatoryGeriatric)
    {
        var deficit = Math.Max(0, mandatoryGeriatric - bands[SeedAgeBand.Geriatric]);
        bands[SeedAgeBand.Geriatric] += deficit;

        while (deficit > 0)
        {
            var donor = new[] { SeedAgeBand.Adult, SeedAgeBand.Pediatric, SeedAgeBand.Infant }
                .Where(band => bands[band] > 0)
                .OrderByDescending(band => bands[band])
                .ThenBy(band => band)
                .FirstOrDefault();

            if (bands[donor] == 0)
            {
                break;
            }

            bands[donor]--;
            deficit--;
        }
    }

    private static List<EncounterProfile> BuildRealisticProfiles(int count)
    {
        var weights = new[]
        {
            (EncounterProfile.RoutineBls, .60),
            (EncounterProfile.RespiratoryEmergency, .10),
            (EncounterProfile.NeurologicalEmergency, .10),
            (EncounterProfile.InterfacilityTransfer, .10),
            (EncounterProfile.TraumaAls, .05),
            (EncounterProfile.CardiacEmergency, .05)
        };
        var counts = AllocateWeightedCounts(count, weights);
        return weights.SelectMany(weight => Enumerable.Repeat(weight.Item1, counts[weight.Item1])).ToList();
    }

    private static Dictionary<T, int> AllocateWeightedCounts<T>(int count, IReadOnlyList<(T Item1, double Item2)> weights) where T : notnull
    {
        var result = weights.ToDictionary(weight => weight.Item1, weight => (int)Math.Floor(count * weight.Item2));
        var remainder = count - result.Values.Sum();
        foreach (var weight in weights
            .Select((weight, index) => (weight, index))
            .OrderByDescending(item => count * item.weight.Item2 - Math.Floor(count * item.weight.Item2))
            .ThenBy(item => item.index)
            .Select(item => item.weight)
            .Take(remainder))
        {
            result[weight.Item1]++;
        }
        return result;
    }

    private List<T> Shuffle<T>(IEnumerable<T> source)
    {
        var items = source.ToList();
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = _context.Random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
        return items;
    }

    /// <summary>
    /// Generates a realistic distribution of encounter profiles.
    /// 60% routine BLS, 20% ALS emergencies, 10% interfacility, 5% trauma, 5% cardiac
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateRealisticMix(int count)
    {
        var routineCount = (int)(count * 0.60);
        var alsCount = (int)(count * 0.20);
        var transferCount = (int)(count * 0.10);
        var traumaCount = (int)(count * 0.05);
        var cardiacCount = count - routineCount - alsCount - transferCount - traumaCount;

        var profiles = new List<EncounterProfile>();
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RoutineBls, routineCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RespiratoryEmergency, alsCount / 2));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.NeurologicalEmergency, alsCount - alsCount / 2));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.InterfacilityTransfer, transferCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.TraumaAls, traumaCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.CardiacEmergency, cardiacCount));

        // Shuffle for variety
        return Shuffle(profiles);
    }

    /// <summary>
    /// Generates an emergency-focused mix.
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateEmergencyMix(int count)
    {
        var cardiacCount = (int)(count * 0.35);
        var traumaCount = (int)(count * 0.25);
        var respiratoryCount = (int)(count * 0.20);
        var neuroCount = (int)(count * 0.10);
        var pediatricCount = count - cardiacCount - traumaCount - respiratoryCount - neuroCount;

        var profiles = new List<EncounterProfile>();
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.CardiacEmergency, cardiacCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.TraumaAls, traumaCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RespiratoryEmergency, respiratoryCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.NeurologicalEmergency, neuroCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.Pediatric, pediatricCount));

        return Shuffle(profiles);
    }

    /// <summary>
    /// Generates an equal distribution across all profile types.
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateDiverseMix(int count)
    {
        var profileTypes = Enum.GetValues<EncounterProfile>();
        var perProfile = count / profileTypes.Length;

        var profiles = new List<EncounterProfile>();
        foreach (var profile in profileTypes)
        {
            profiles.AddRange(Enumerable.Repeat(profile, perProfile));
        }

        // Fill remainder with routine
        var remainder = count - profiles.Count;
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RoutineBls, remainder));

        return Shuffle(profiles);
    }

    /// <summary>
    /// Generates a cardiac-focused mix for specific testing.
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateCardiacFocusMix(int count)
    {
        var cardiacCount = (int)(count * 0.70);
        var otherCount = count - cardiacCount;

        var profiles = new List<EncounterProfile>();
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.CardiacEmergency, cardiacCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RoutineBls, otherCount / 2));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RespiratoryEmergency, otherCount - otherCount / 2));

        return Shuffle(profiles);
    }

    /// <summary>
    /// Generates a trauma-focused mix for specific testing.
    /// </summary>
    private IEnumerable<EncounterProfile> GenerateTraumaFocusMix(int count)
    {
        var traumaCount = (int)(count * 0.70);
        var otherCount = count - traumaCount;

        var profiles = new List<EncounterProfile>();
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.TraumaAls, traumaCount));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.RoutineBls, otherCount / 2));
        profiles.AddRange(Enumerable.Repeat(EncounterProfile.CardiacEmergency, otherCount - otherCount / 2));

        return Shuffle(profiles);
    }

    #endregion
}