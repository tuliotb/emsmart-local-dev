using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;
using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EMSmart.Seeder.Specs;

/// <summary>
/// Seeds one spec in a single transaction: takes an advisory lock on the spec's identity,
/// optionally deletes the rows it owns, ensures the baseline lookups, then creates or reuses
/// its providers, payors, patients, encounters and generic entities.
/// </summary>
public sealed class SpecRunner
{
    /// <summary>
    /// The legacy system older Seeder versions stamped on encounters. E2 skips Billing Rules for any
    /// legacy system other than EMSmart1, so seeded encounters now leave it null and are recognized by
    /// their <c>SEED-SPEC-</c> legacy account ID alone. Reused encounters still carrying it are cleared.
    /// </summary>
    internal const string FormerSeedLegacySystem = "EMSmart.Seeder";

    private readonly SeedContext _context;
    private readonly SeedSpec _spec;
    private readonly HashSet<int> _createdProviderIds = [];
    private readonly ModelGraphEngine _engine;
    private readonly Dictionary<PatientSpec, Patient> _patients = new();
    private readonly string _runKey;

    public SpecRunner(SeedContext context, SeedSpec spec, string? runKey = null)
    {
        _context = context;
        _spec = spec;
        _engine = new ModelGraphEngine(context);
        _runKey = runKey ?? Guid.NewGuid().ToString("N");
    }

    /// <summary>
    /// Set by the CLI after it has checked the connection string and the local-v1 marker on this connection,
    /// so a run does not repeat those checks. Other callers leave it unset and the runner checks the target itself.
    /// </summary>
    internal bool TargetValidated { get; init; }

    private DateTime Now => DateTime.SpecifyKind(_context.Now, DateTimeKind.Unspecified);
    private string IdentityPrefix => SpecValidator.IdentityPrefix + _spec.Key;

    public async Task<SeedRunReport> RunAsync(SeedRunMode mode, bool dryRun = false, bool allowReset = false, string? scenarioName = null)
    {
        var ct = _context.CancellationToken;
        var db = _context.Db;
        if (mode == SeedRunMode.ResetScenario && !allowReset)
        {
            throw new InvalidOperationException("ResetScenario requires explicit destructive-operation approval from the caller.");
        }
        if (db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException("SpecRunner requires a clean DbContext. Save or discard pending changes first.");
        }
        if (db.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("SpecRunner must own its transaction. Commit or roll back the existing transaction first.");
        }

        if (!TargetValidated)
        {
            await ValidateTargetAsync(db, ct);
        }
        _context.Reset();
        _patients.Clear();
        var startedAt = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        using var details = new SeedRunDetails(db);
        details.Start();
        var committing = false;
        try
        {
            // LegacyAccountId is not unique in E2, so serialize runs of the same spec.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({IdentityPrefix}, 0))", ct);
            if (mode == SeedRunMode.ResetScenario)
            {
                await CleanupAsync(ct);
            }
            await BaselineLookups.EnsureAsync(_context, ct);
            var links = await SeedAsync(mode, ct);

            var entities = await details.GetEntitiesAsync(_context, links, ct);
            var completedAt = DateTime.UtcNow;
            var report = new SeedRunReport
            {
                ScenarioName = scenarioName ?? $"spec-{_spec.Key}",
                Mode = mode.ToString(),
                FakerSeed = _context.Seed,
                TargetDatabase = "local",
                StartedAt = startedAt,
                CompletedAt = completedAt,
                DurationMs = (long)(completedAt - startedAt).TotalMilliseconds,
                EntityCounts = _context.CreatedCounts,
                GeneratedKeys = _context.NaturalKeys(),
                Metrics = _context.Metrics,
                Succeeded = true,
                DryRun = dryRun,
                Entities = entities,
                Created = details.Created,
                Inserted = entities.Encounters.Count(row => !row.Reused),
                Reused = entities.Encounters.Count(row => row.Reused)
            };
            if (dryRun)
            {
                await RollbackAsync(transaction, null);
                return report with { RolledBack = true, EntityCounts = report.Created };
            }

            committing = true;
            await transaction.CommitAsync(CancellationToken.None);
            return report;
        }
        catch (Exception exception) when (!committing)
        {
            await RollbackAsync(transaction, exception);
            if (exception is OperationCanceledException)
            {
                throw;
            }

            var completedAt = DateTime.UtcNow;
            return new SeedRunReport
            {
                ScenarioName = scenarioName ?? $"spec-{_spec.Key}",
                Mode = mode.ToString(),
                FakerSeed = _context.Seed,
                TargetDatabase = "local",
                StartedAt = startedAt,
                CompletedAt = completedAt,
                DurationMs = (long)(completedAt - startedAt).TotalMilliseconds,
                Succeeded = false,
                RolledBack = true,
                DryRun = dryRun,
                Error = SeedError.FromException(exception, "run_scenario"),
                ErrorMessage = exception.Message
            };
        }
    }

    private async Task RollbackAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, Exception? original)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception rollback) when (original is not null)
        {
            throw new AggregateException("The seed run failed and its rollback also failed.", original, rollback);
        }
        finally
        {
            _context.Reset();
        }
    }

    private static async Task ValidateTargetAsync(DbContext db, CancellationToken ct)
    {
        if (db.Database.GetDbConnection() is not NpgsqlConnection connection)
        {
            throw new InvalidOperationException("The Seeder supports guarded PostgreSQL targets only.");
        }

        DatabaseGuard.Parse(connection.ConnectionString);
        var opened = connection.State != ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(ct);
        }
        try
        {
            await DatabaseGuard.ValidateConnectedAsync(connection, ct);
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    /// <summary>Deletes every encounter this spec owns (including appended copies) and their orphaned patients.</summary>
    private async Task CleanupAsync(CancellationToken ct)
    {
        var prefix = IdentityPrefix;
        var childPrefix = prefix + SpecValidator.IdentitySeparator;
        var owned = await _context.Db.Encounters
            .Where(row => row.LegacyAccountId != null &&
                (row.LegacyAccountId == prefix || row.LegacyAccountId.StartsWith(childPrefix)))
            .Select(row => new { row.Id, row.PatientId })
            .ToListAsync(ct);
        await new ModelAwareCleanup(_context.Db).CleanupAsync(owned.Select(row => row.Id).ToArray(),
            owned.Where(row => row.PatientId.HasValue).Select(row => row.PatientId!.Value).Distinct().ToArray(), ct);
    }

    private async Task<IReadOnlyDictionary<string, object>> SeedAsync(SeedRunMode mode, CancellationToken ct)
    {
        var links = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _spec.Encounters.Count; i++)
        {
            var fixture = _spec.Encounters[i];
            var identity = SpecValidator.Identity(_spec.Key, fixture, i);
            if (mode == SeedRunMode.Append)
            {
                identity = AppendIdentity(identity);
            }

            var patientSpec = Merge(_spec.Patient, fixture.Patient);
            var existing = await _context.Db.Encounters.Include(row => row.Patient).Include(row => row.Provider)
                .Include(row => row.PrimaryPayor)
                .SingleOrDefaultAsync(row => row.LegacyAccountId == identity, ct);
            if (existing?.Patient is { } existingPatient)
            {
                _patients.TryAdd(patientSpec, existingPatient);
            }
            if (existing is not null)
            {
                if (existing.LegacySystem == FormerSeedLegacySystem)
                {
                    existing.LegacySystem = null;
                    await _context.Db.SaveChangesAsync(ct);
                }
                await ApplyReusedOverridesAsync(existing, fixture, ct);
            }

            var encounter = existing ?? await CreateEncounterAsync(identity, fixture, patientSpec, ct);
            _context.Register(encounter);
            _context.RecordEncounter(created: existing is null);
            var encounterKey = SpecValidator.GetEncounterKey(fixture, i);
            foreach (var (name, row) in new (string, object?)[]
                     {
                         ("provider", encounter.Provider), ("patient", encounter.Patient), ("payor", encounter.PrimaryPayor)
                     })
            {
                if (row is not null)
                {
                    var registered = _context.Register(row);
                    links.TryAdd(name, registered);
                    links[$"{encounterKey}.{name}"] = registered;
                }
            }
            links.Add(encounterKey, encounter);
            if (_spec.Encounters.Count == 1)
            {
                links.Add("encounter", encounter);
            }
        }

        if (_spec.Encounters.Count == 0)
        {
            if (_spec.Provider is not null)
            {
                links.Add("provider", await EnsureProviderAsync(_spec.Provider, ct));
            }
            if (_spec.Payor is not null)
            {
                links.Add("payor", await EnsurePayorAsync(_spec.Payor, ct));
            }
            if (_spec.Patient is not null)
            {
                links.Add("patient", await EnsurePatientAsync(_spec.Patient, ct));
            }
        }

        foreach (var entity in _spec.Entities)
        {
            var parents = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var (foreignKey, reference) in SpecValidator.ReadLinks(entity, entity.Key ?? entity.Type))
            {
                parents.Add(foreignKey ?? reference, links.TryGetValue(reference, out var parent)
                    ? parent : throw SpecValidator.Error("entities.linkTo", $"Link '{reference}' did not resolve to a seeded row."));
            }

            // Append copies encounters only. A row linked to a new encounter never matches an existing one,
            // while shared rows (a Location matched by name, a payor by its unique name) are reused.
            var row = await _engine.FindEntityAsync(entity.Type, entity.Values, parents, ct);
            row = row is null ? await _engine.CreateEntityAsync(entity.Type, entity.Values, parents, ct) : _context.Register(row);
            if (entity.Key is { } key)
            {
                links.Add(key, row);
            }
        }

        await EnableBillingRuleTriggersAsync(ct);
        return links;
    }

    /// <summary>
    /// E2 starts no Billing Rules trigger for a provider without an enabled configuration row. Providers this
    /// run created get every trigger type the fixture's own entities didn't configure, enabled.
    /// </summary>
    private async Task EnableBillingRuleTriggersAsync(CancellationToken ct)
    {
        foreach (var providerId in _createdProviderIds)
        {
            var configured = await _context.Db.ProviderBillingRuleConfigurations.Where(row => row.ProviderId == providerId)
                .Select(row => row.RuleType).ToListAsync(ct);
            foreach (var ruleType in Enum.GetValues<EncounterBillingRuleType>().Except(configured))
            {
                await _engine.InsertAsync(new ProviderBillingRuleConfiguration
                {
                    ProviderId = providerId,
                    RuleType = ruleType,
                    IsEnabled = true,
                    CreatedAtTimestamp = Now,
                    UpdatedAtTimestamp = Now,
                    CreatedByUserName = "Local Seeder",
                    UpdatedByUserName = "Local Seeder"
                }, ct: ct);
            }
        }
    }

    /// <summary>
    /// A reused encounter keeps its provider and payors, but explicit provider and payor properties still
    /// apply to the matching rows (resolved by name/alias/state so payor reordering never targets the wrong payor).
    /// </summary>
    private async Task ApplyReusedOverridesAsync(Encounter encounter, EncounterSpec fixture, CancellationToken ct)
    {
        var providerSpec = Merge(_spec.Provider, fixture.Provider);
        if (providerSpec.Properties is { Count: > 0 })
        {
            if (providerSpec.Name is not null || providerSpec.Alias is not null || providerSpec.Npi is not null ||
                providerSpec.Ein is not null || providerSpec.State is not null)
            {
                await EnsureProviderAsync(providerSpec, ct);
            }
            else if (encounter.Provider is { } provider)
            {
                _engine.ApplyOverrides(provider, providerSpec.Properties);
                await _context.Db.SaveChangesAsync(ct);
            }
        }

        IReadOnlyList<PayorSpec> payorSpecs = fixture.Payors.Count > 0 ? fixture.Payors : [Merge(_spec.Payor, fixture.Payor)];
        var anonymousSpecs = new List<(int Index, Dictionary<string, System.Text.Json.JsonElement> Properties)>();
        for (var i = 0; i < payorSpecs.Count; i++)
        {
            var payorSpec = payorSpecs[i];
            if (payorSpec.Properties is not { Count: > 0 })
            {
                continue;
            }
            if (payorSpec.Name is not null || payorSpec.Alias is not null || payorSpec.State is not null)
            {
                await EnsurePayorAsync(payorSpec, ct);
            }
            else
            {
                anonymousSpecs.Add((i, payorSpec.Properties));
            }
        }

        if (anonymousSpecs.Count > 0)
        {
            var payors = await _context.Db.EncounterPayors.Where(row => row.EncounterId == encounter.Id)
                .OrderBy(row => row.Order).Select(row => row.Payor!).ToListAsync(ct);
            var changed = false;
            foreach (var (index, payorProperties) in anonymousSpecs)
            {
                if (index < payors.Count)
                {
                    _engine.ApplyOverrides(payors[index], payorProperties);
                    changed = true;
                }
            }
            if (changed)
            {
                await _context.Db.SaveChangesAsync(ct);
            }
        }
    }

    private string AppendIdentity(string identity)
    {
        var suffix = ":a" + _runKey[..6];
        return identity.Length + suffix.Length <= 32
            ? identity + suffix
            : throw SpecValidator.Error("key", "The seed identity has no room for the append suffix. Shorten the spec or encounter key.",
                hint: $"Append adds '{suffix}', so specKey + encounterKey must be at most 13 characters.");
    }

    private async Task<Encounter> CreateEncounterAsync(string identity, EncounterSpec fixture, PatientSpec patientSpec, CancellationToken ct)
    {
        var provider = await EnsureProviderAsync(Merge(_spec.Provider, fixture.Provider), ct);
        var payors = new List<Payor>();
        foreach (var payorSpec in fixture.Payors.Count > 0 ? fixture.Payors : [Merge(_spec.Payor, fixture.Payor)])
        {
            payors.Add(await EnsurePayorAsync(payorSpec, ct));
        }
        var payor = payors[0];
        var patient = await EnsurePatientAsync(patientSpec, ct);

        var response = await FindLookupAsync(_context.Db.ResponseTypes, fixture.ResponseType ?? "Emergency", "responseType", ct);
        var level = await FindLookupAsync(_context.Db.LevelsOfService, fixture.LevelOfService ?? "BLS", "levelOfService", ct);
        var track = await FindLookupAsync(_context.Db.Tracks, fixture.Track ?? "Standard Track", "track", ct);
        var stepId = await FindTrackStepAsync(track, fixture.Step, ct);
        var serviceDate = DateTime.SpecifyKind(fixture.DateOfService?.ToDateTime(TimeOnly.MinValue) ?? Now.Date, DateTimeKind.Unspecified);
        var status = SpecValidator.ParseEnum<EncounterStatus>(fixture.Status) ?? EncounterStatus.New;
        var approved = status == EncounterStatus.Approved;
        var hash = Hash(identity);
        // E2's Approved validator requires a nonzero loaded mileage.
        var mileage = fixture.Mileage ?? (approved ? DefaultApprovedMileage : 0);
        var origin = await EnsureLocationAsync(ResidenceLocationName, "Residence", patient.ResidenceState ?? UsStateCode.NC, ct);
        var destination = await EnsureLocationAsync(null, "Hospital", provider.PhysicalState ?? UsStateCode.NC, ct);

        var encounter = new Encounter
        {
            ProviderId = provider.Id,
            PatientId = patient.Id,
            PrimaryPayorId = payor.Id,
            CurrentPayorId = payor.Id,
            TrackId = track.Id,
            StepId = stepId,
            LevelOfServiceId = level.Id,
            ResponseTypeId = response.Id,
            LegacyAccountId = identity,
            EncounterNumber = fixture.EncounterNumber ?? $"{serviceDate.Year % 100:00}-E{hash % 1_000_000:000000}",
            EncounterSequence = await NextSequenceAsync(serviceDate, (int)(hash % 100_000) + 1, ct),
            Status = status,
            DateOfServiceDate = serviceDate,
            IncidentNumber = $"{hash % 1_000_000:000000}",
            LoadedMileage = mileage,
            TotalMileage = mileage,
            IsBilledAsEmergency = response.Category == ResponseTypeCategory.Emergent,
            IsMedicallyNecessary = true,
            // The fields below are the ones E2's EncounterApprovedValidator requires, so a seeded encounter
            // round-trips through PUT /v1/encounters: origin (the patient's residence), destination,
            // transport reason and assignment acceptance.
            OriginLocationId = origin.Id,
            OriginAddress1 = patient.ResidenceAddress1,
            OriginCity = patient.ResidenceCity,
            OriginState = patient.ResidenceState,
            OriginZipCode = patient.ResidenceZipCode,
            OriginCounty = patient.ResidenceCounty,
            DestinationLocationId = destination.Id,
            DestinationAddress1 = destination.PhysicalAddress1,
            DestinationCity = destination.PhysicalCity,
            DestinationState = destination.PhysicalState,
            DestinationZipCode = destination.PhysicalZipCode,
            TransportReason = TransportReason.A,
            IsAssignmentAccepted = payor.IsDefaultAssignmentPaymentAccepted ?? true,
            SignatureType = SignatureType.Release_Assign,
            // Match the seeded Residence -> Hospital locations so Angular's Billing tab allows Approval.
            IsDefaultHcpcsModifier = true,
            HcpcsModifiers = "RH",
            CreateTimestamp = Now,
            ApprovedDateTime = approved ? Now : null
        };
        await _engine.InsertAsync(encounter, SpecValidator.MappedProperties(fixture), ct);
        if (SpecValidator.ReadBadDebtBalance(fixture) is { } badDebtBalance)
        {
            await AddTagAsync(encounter, SpecValidator.BadDebtBalanceTag, badDebtBalance, ct);
        }

        // The primary payor may have been overridden through encounter properties.
        var primary = encounter.PrimaryPayorId is int primaryId && primaryId != payor.Id
            ? await _context.Db.Payors.SingleAsync(row => row.Id == primaryId, ct) : payor;
        payors[0] = primary;
        for (var i = 0; i < payors.Count; i++)
        {
            await _engine.InsertAsync(new EncounterPayor
            {
                EncounterId = encounter.Id, PayorId = payors[i].Id, Order = i + 1, CreatedAtTimestamp = Now, UpdatedAtTimestamp = Now
            }, ct: ct);
        }

        if (fixture.ChiefComplaint is { } complaint)
        {
            await _engine.InsertAsync(new EncounterNarrative { EncounterId = encounter.Id, Narrative = complaint, CreatedAtTimestamp = Now }, ct: ct);
        }

        foreach (var note in fixture.Notes)
        {
            var category = await EnsureNoteCategoryAsync(note.Category, ct);
            var row = await _engine.InsertAsync(new EncounterNote
            {
                EncounterId = encounter.Id, EncounterNoteCategoryId = category.Id, Note = note.Body,
                CreatedByUserOrSource = "seeder", CreatedAtTimestamp = Now, UpdatedByUserOrSource = "seeder", UpdatedAtTimestamp = Now
            }, ct: ct);
            if (note.IsPinned)
            {
                // E2 has no pin flag on encounter notes; keep the fixture marker as a tag keyed by note ID.
                await AddTagAsync(encounter, SpecValidator.PinTagPrefix + row.Id, "true", ct);
            }
        }

        // E2 rejects an Approved encounter without a diagnosis or without a non-mileage charge.
        var diagnoses = fixture.Diagnoses.Count > 0 || !approved ? fixture.Diagnoses : [DefaultDiagnosisCode];
        var chargeSpecs = fixture.Charges.Count > 0 || !approved ? fixture.Charges
            : [new ChargeSpec { Key = "base", Hcpcs = DefaultBaseRateHcpcs(level.Name, response.Category) }];
        for (var i = 0; i < diagnoses.Count; i++)
        {
            var diagnosis = await EnsureDiagnosisAsync(diagnoses[i], ct);
            await _engine.InsertAsync(new EncounterDiagnosis
            {
                EncounterId = encounter.Id, DiagnosisId = diagnosis.Id, Order = i + 1, CreatedAtTimestamp = Now, UpdatedAtTimestamp = Now
            }, ct: ct);
        }

        var charges = new List<EncounterTransaction>();
        var chargesByKey = new Dictionary<string, EncounterTransaction>(StringComparer.OrdinalIgnoreCase);
        var sequence = 1;
        foreach (var chargeSpec in chargeSpecs)
        {
            var charge = await AddChargeAsync(encounter, chargeSpec, sequence++, ct);
            charges.Add(charge);
            if (chargeSpec.Key is { } key)
            {
                chargesByKey[key] = charge;
            }
        }
        foreach (var creditSpec in fixture.Credits)
        {
            var target = creditSpec.ChargeKey is { } key ? chargesByKey[key] : charges.FirstOrDefault();
            var creditPayor = creditSpec.Payor is null ? primary : await EnsurePayorAsync(creditSpec.Payor, ct);
            await AddCreditAsync(encounter, creditPayor, creditSpec, target, sequence++, ct);
        }

        foreach (var tag in fixture.Tags.Distinct(StringComparer.Ordinal))
        {
            await AddTagAsync(encounter, tag, tag, ct);
        }

        encounter.Provider = provider;
        encounter.Patient = patient;
        encounter.PrimaryPayor = primary;
        return encounter;
    }

    private const string DefaultDiagnosisCode = "R69";
    private const decimal DefaultApprovedMileage = 5m;
    private const string ResidenceLocationName = "Patient Residence";

    private static string DefaultBaseRateHcpcs(string? levelOfService, ResponseTypeCategory? response) =>
        levelOfService?.ToUpperInvariant() switch
        {
            "ALS" => "A0427",
            "ALS2" => "A0433",
            "SCT" => "A0434",
            _ => response == ResponseTypeCategory.Non_Emergent ? "A0428" : "A0429"
        };

    /// <summary>Resolves the step among the track's configured steps; the first step when none is named.</summary>
    private async Task<int?> FindTrackStepAsync(Track track, string? stepName, CancellationToken ct)
    {
        var steps = await _context.Db.TrackStepConfigurations.Where(row => row.TrackId == track.Id)
            .OrderBy(row => row.Order).Select(row => new { row.StepId, row.Step!.Name }).ToListAsync(ct);
        if (stepName is null)
        {
            return steps.Select(row => row.StepId).FirstOrDefault();
        }

        return steps.FirstOrDefault(row => string.Equals(row.Name, stepName, StringComparison.OrdinalIgnoreCase))?.StepId
            ?? throw new SeedValidationException("resolve_reference", nameof(Step), "step",
                $"Track '{track.Name}' has no step named '{stepName}'.",
                steps.Count == 0 ? "Pick a track with configured steps." : $"Use one of: {string.Join(", ", steps.Select(row => row.Name))}.");
    }

    /// <summary>
    /// The generic residence used as every encounter's origin, or one hospital per state as its destination.
    /// </summary>
    private async Task<Location> EnsureLocationAsync(string? name, string typeName, UsStateCode state, CancellationToken ct)
    {
        var place = Place(state);
        var locationName = name ?? $"{place.City} General Hospital";
        var type = await _context.Db.LocationTypes.OrderBy(row => row.Id).FirstAsync(row => row.Name == typeName, ct);
        return await BaselineLookups.EnsureAsync<Location>(_context, _engine,
            row => row.Name == locationName,
            () => new Location
            {
                Name = locationName, LocationTypeId = type.Id, IsEnabled = true, IsGenericFacility = name is not null,
                PhysicalAddress1 = name is null ? "500 Medical Center Drive" : "100 Main Street",
                PhysicalCity = place.City, PhysicalState = place.State, PhysicalZipCode = place.Zip, PhysicalCounty = place.County
            }, ct);
    }

    private async Task<int> NextSequenceAsync(DateTime serviceDate, int start, CancellationToken ct)
    {
        var yearStart = new DateTime(serviceDate.Year, 1, 1);
        var nextYear = yearStart.AddYears(1);
        var used = (await _context.Db.Encounters
                .Where(row => row.EncounterSequence != null && row.DateOfServiceDate >= yearStart && row.DateOfServiceDate < nextYear)
                .Select(row => row.EncounterSequence!.Value).ToListAsync(ct))
            .ToHashSet();
        var sequence = start;
        while (used.Contains(sequence))
        {
            sequence = sequence >= 100_000 ? 1 : sequence + 1;
        }
        return sequence;
    }

    internal async Task<Provider> EnsureProviderAsync(ProviderSpec fixture, CancellationToken ct)
    {
        var name = fixture.Name ?? fixture.Alias ?? $"Seed {_spec.Key} Provider";
        var state = SpecValidator.ParseEnum<UsStateCode>(fixture.State);
        var provider = await _context.Db.Providers.OrderBy(row => row.Id).FirstOrDefaultAsync(
            row => (row.DisplayName == name || row.LegalName == name ||
                    (fixture.Alias != null && row.ProviderAliases.Any(alias => alias.Alias == fixture.Alias)) ||
                    (fixture.Npi != null && row.Npi == fixture.Npi)) &&
                (state == null || (row.PhysicalState == state && row.RemittanceState == state)) &&
                (fixture.Npi == null || row.Npi == fixture.Npi) &&
                (fixture.Ein == null || row.FederalTaxId == fixture.Ein), ct);
        if (provider is null)
        {
            var place = Place(state ?? UsStateCode.NC);
            var hash = Hash(name);
            var processingCenter = await _context.Db.ProcessingCenters.OrderBy(row => row.Id).Select(row => (int?)row.Id).FirstOrDefaultAsync(ct);
            provider = await _engine.InsertAsync(new Provider
            {
                LegalName = name,
                DisplayName = name,
                DoingBusinessAsName = name,
                Status = ProviderStatus.Active,
                ProviderType = ProviderType.Professional,
                PhysicalAddress1 = "100 Main Street",
                PhysicalCity = place.City,
                PhysicalState = place.State,
                PhysicalZipCode = place.Zip,
                PhysicalCounty = place.County,
                RemittanceAddress1 = "PO Box 1000",
                RemittanceCity = place.City,
                RemittanceState = place.State,
                RemittanceZipCode = place.Zip,
                RemittanceCounty = place.County,
                AccountManager = "Local Seeder",
                BillingMethod = ProviderBillingMethod.Method_II,
                Phone1 = $"({place.AreaCode}) 555-{hash % 10_000:0000}",
                Email = "billing@example.com",
                FederalTaxId = fixture.Ein ?? $"{hash % 900_000_000 + 100_000_000}",
                Npi = fixture.Npi ?? $"1{hash % 1_000_000_000:000000000}",
                ContractGoLiveDate = new DateTime(2020, 1, 1),
                FirstDateOfService = new DateTime(2020, 1, 1),
                LastDateOfService = new DateTime(2099, 12, 31),
                FiscalYearStart = new DateTime(Now.Year, 1, 1),
                IsInCollections = false,
                IsInDebtSetoff = false,
                IsInWageGarnishment = false,
                IsEligibilityCheckEnabled = true,
                BillingProcessingCenterId = processingCenter,
                AccountsReceivableProcessingCenterId = processingCenter,
                PostingProcessingCenterId = processingCenter,
                MailRoomProcessingCenterId = processingCenter,
                DefaultTaxonomyId = await _context.Db.TaxonomyCodes.Where(row => row.Code == "341600000X").Select(row => (int?)row.Id).FirstOrDefaultAsync(ct),
                EpcrId = await _context.Db.EPcrVendors.OrderBy(row => row.Id).Select(row => (int?)row.Id).FirstOrDefaultAsync(ct)
            }, fixture.Properties, ct);
            _createdProviderIds.Add(provider.Id);
        }
        else if (fixture.Properties is { Count: > 0 })
        {
            _engine.ApplyOverrides(provider, fixture.Properties);
            await _context.Db.SaveChangesAsync(ct);
        }

        _context.Register(provider);
        if (fixture.Alias is { } alias && !await _context.Db.Set<ProviderAlias>().AnyAsync(row => row.ProviderId == provider.Id && row.Alias == alias, ct))
        {
            await _engine.InsertAsync(new ProviderAlias { ProviderId = provider.Id, Alias = alias, CreatedAtTimestamp = Now, UpdatedAtTimestamp = Now }, ct: ct);
        }
        return provider;
    }

    internal async Task<Payor> EnsurePayorAsync(PayorSpec fixture, CancellationToken ct)
    {
        var state = SpecValidator.ParseEnum<UsStateCode>(fixture.State);
        var alias = fixture.Alias ?? (fixture.Name is null ? "SelfPay" : null);
        var typeName = alias is null ? null : SpecValidator.PayorTypeName(alias);
        var upperTypeName = typeName?.ToUpperInvariant();
        var payors = _context.Db.Payors.OrderBy(row => row.Id);
        Payor? payor;
        string internalName;
        if (fixture.Name is { } name)
        {
            var upper = name.ToUpperInvariant();
            payor = await payors.FirstOrDefaultAsync(row => row.InternalName!.ToUpper() == upper || row.ExternalName!.ToUpper() == upper, ct);
            internalName = name;
        }
        else
        {
            // An alias resolves to a payor of that type, then to the canonical name (BILL PATIENT, MEDICARE, FL COMMERCIAL, ...).
            payor = await payors.FirstOrDefaultAsync(row => row.PayorType!.Name!.ToUpper() == upperTypeName &&
                (state == null || row.PrimaryState == state), ct);
            internalName = typeName == "Self-Pay" && state is null ? "BILL PATIENT" : $"{(state is null ? "" : state + " ")}{upperTypeName}";
            payor ??= await payors.FirstOrDefaultAsync(row => row.InternalName!.ToUpper() == internalName &&
                (state == null || row.PrimaryState == state), ct);
        }

        if (payor is null)
        {
            var type = typeName is null
                ? await _context.Db.PayorTypes.OrderBy(row => row.Id).FirstAsync(row => row.Name == "Commercial", ct)
                : await _context.Db.PayorTypes.OrderBy(row => row.Id).FirstOrDefaultAsync(row => row.Name!.ToUpper() == upperTypeName, ct)
                  ?? await _engine.InsertAsync(new PayorType { Name = typeName, PaymentSourceCode = "ZZ", IsEnabled = true }, ct: ct);
            var financialClass = await _context.Db.PayorFinancialClasses.OrderBy(row => row.Id)
                .FirstOrDefaultAsync(row => row.Name == type.Name, ct) ?? await _context.Db.PayorFinancialClasses.OrderBy(row => row.Id).FirstAsync(ct);
            var created = BaselineLookups.NewPayor(internalName, fixture.Name ?? internalName, type, financialClass,
                new DateTime(2020, 1, 1), new DateTime(2099, 12, 31));
            created.PrimaryState = state ?? created.PrimaryState;
            payor = await _engine.InsertAsync(created, fixture.Properties, ct);
        }
        else if (fixture.Properties is { Count: > 0 })
        {
            _engine.ApplyOverrides(payor, fixture.Properties);
            await _context.Db.SaveChangesAsync(ct);
        }
        return _context.Register(payor);
    }

    private async Task<Patient> EnsurePatientAsync(PatientSpec fixture, CancellationToken ct)
    {
        if (_patients.TryGetValue(fixture, out var existing))
        {
            return existing;
        }

        string[] firstNames = ["Avery", "Jordan", "Taylor", "Morgan", "Casey", "Riley", "Quinn", "Parker"];
        string[] lastNames = ["Brooks", "Carter", "Hayes", "Bennett", "Reed", "Foster", "Coleman", "Price"];
        var hash = Hash($"{_spec.Key}|{fixture.FirstName}|{fixture.LastName}|{fixture.DateOfBirth}|{fixture.Age}|{_patients.Count}");
        var first = fixture.FirstName ?? firstNames[hash % (uint)firstNames.Length];
        var last = fixture.LastName ?? lastNames[(hash / 8) % (uint)lastNames.Length];
        var place = Place(SpecValidator.ParseEnum<UsStateCode>(fixture.State) ?? UsStateCode.NC);
        var gender = SpecValidator.ParseEnum<Gender>(fixture.Gender) ?? (hash % 2 == 0 ? Gender.Female : Gender.Male);
        var birthDate = fixture.DateOfBirth?.ToDateTime(TimeOnly.MinValue) ?? Now.Date.AddYears(-(fixture.Age ?? 40 + (int)(hash % 45)));
        // Area numbers 900-999 are never issued, so the SSN is clearly fake but well-formed.
        var ssn = fixture.Ssn ?? $"9{hash % 100:00}-{hash / 100 % 99 + 1:00}-{hash / 10_000 % 9999 + 1:0000}";
        var phone = $"({place.AreaCode}) 555-{hash / 7 % 10_000:0000}";
        var minor = IsMinor(birthDate, place.State);
        var patient = new Patient
        {
            FirstName = first,
            LastName = last,
            Gender = gender,
            BirthDate = birthDate,
            SSN = ssn,
            ResidenceAddress1 = $"{hash % 900 + 100} Oak Street",
            ResidenceCity = place.City,
            ResidenceState = place.State,
            ResidenceZipCode = place.Zip,
            ResidenceCounty = place.County,
            ResidencePhoneNumberType = PhoneNumberType.Mobile,
            ResidencePhoneNumber = phone,
            Email = $"{first}.{last}@example.com".ToLowerInvariant(),
            IsImporting = false,
            IsMailingAddressUsed = false,
            UpdatedAtTimestamp = Now
        };

        // E2 approves an encounter only when the patient has a complete responsible party. An adult is their own
        // responsible party, and E2 then requires those fields to mirror the patient; a minor's is a parent.
        patient.ResponsiblePartyRelationship = minor ? ResponsiblePartyRelationship.Mother : ResponsiblePartyRelationship.Self;
        patient.ResponsiblePartyFirstName = minor ? "Jordan" : first;
        patient.ResponsiblePartyLastName = last;
        patient.ResponsiblePartyGender = minor ? Gender.Female : gender;
        patient.ResponsiblePartyBirthDate = minor ? null : birthDate;
        patient.ResponsiblePartySSN = minor ? null : ssn;
        patient.ResponsiblePartyAddress1 = patient.ResidenceAddress1;
        patient.ResponsiblePartyCity = place.City;
        patient.ResponsiblePartyState = place.State;
        patient.ResponsiblePartyZipCode = place.Zip;
        patient.ResponsiblePartyCounty = place.County;
        patient.ResponsiblePartyPhoneNumberType = PhoneNumberType.Mobile;
        patient.ResponsiblePartyPhoneNumber = phone;

        patient = await _engine.InsertAsync(patient, ct: ct);
        _patients.Add(fixture, patient);
        return patient;
    }

    // Mirrors E2's PatientValidatorService.IsPatientMinor, evaluated on the seed clock.
    private bool IsMinor(DateTime birthDate, UsStateCode state)
    {
        var age = Now.Year - birthDate.Year - (Now.Date < birthDate.AddYears(Now.Year - birthDate.Year) ? 1 : 0);
        return age < state switch
        {
            UsStateCode.NE or UsStateCode.AL => 19,
            UsStateCode.MS => 21,
            UsStateCode.OR => 15,
            _ => 18
        };
    }

    private async Task<EncounterNoteCategory> EnsureNoteCategoryAsync(string? name, CancellationToken ct) =>
        await BaselineLookups.EnsureAsync<EncounterNoteCategory>(_context, _engine, row => row.Name == (name ?? "General"),
            () => new EncounterNoteCategory
            {
                Name = name ?? "General", Type = EncounterNoteCategoryType.Encounter_Note, IsEnabled = true, IsAcceptingResponses = true
            }, ct);

    private async Task<Diagnosis> EnsureDiagnosisAsync(string value, CancellationToken ct)
    {
        var upper = value.ToUpperInvariant();
        var isCode = value.Length is >= 3 and <= 8 && char.IsAsciiLetter(value[0]) && char.IsAsciiDigit(value[1]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c == '.');
        return await BaselineLookups.EnsureAsync<Diagnosis>(_context, _engine,
            row => row.Icd10Code!.ToUpper() == upper || row.Description!.ToUpper() == upper,
            // Free text gets R69 (illness, unspecified) because the code column is required. Like the baseline
            // diagnoses, a custom one is effective for every seeded date of service.
            () => new Diagnosis
            {
                Description = value, Icd10Code = isCode ? upper : DefaultDiagnosisCode,
                EffectiveOnDate = new DateTime(2020, 1, 1), EffectiveUntilDate = new DateTime(2099, 12, 31)
            }, ct);
    }

    // E2 posts transactions on any encounter past New, and keeps them Pending on a New encounter.
    private static EncounterTransactionStatus DefaultTransactionStatus(Encounter encounter) =>
        encounter.Status == EncounterStatus.New ? EncounterTransactionStatus.Pending : EncounterTransactionStatus.Posted;

    internal async Task<EncounterTransaction> AddChargeAsync(
        Encounter encounter, ChargeSpec fixture, int sequence, CancellationToken ct)
    {
        var code = fixture.Hcpcs.ToUpperInvariant();
        var hcpcs = await BaselineLookups.EnsureAsync<HcpcsCode>(_context, _engine, row => row.Code == code,
            () => new HcpcsCode { Code = code, Description = code }, ct);
        var mileage = code is "A0425" or "A0435" or "A0436";
        var chargeType = await BaselineLookups.EnsureAsync<ChargeType>(_context, _engine, row => row.Name == (mileage ? "Mileage" : "Base Rate"),
            () => new ChargeType { Name = mileage ? "Mileage" : "Base Rate", IsEnabled = true }, ct);
        var charge = await BaselineLookups.EnsureAsync<Charge>(_context, _engine, row => row.HcpcsCodeId == hcpcs.Id, () => new Charge
        {
            HcpcsCodeId = hcpcs.Id, ChargeTypeId = chargeType.Id, GeneralDescription = code, BillingDescription = code,
            SystemCode = mileage ? ChargeSystemCode.Mileage : ChargeSystemCode.Base_Rate,
            IsEnabled = true, IsAppliedToAllProviders = true, IsMileageQuantityAutoUpdated = mileage
        }, ct);
        var period = await EnsureAccountingPeriodAsync(encounter, ct);

        var quantity = SpecValidator.ChargeQuantity(fixture);
        var cents = checked((int)((fixture.UnitPrice ?? SpecValidator.DefaultChargeUnitPrice) * 100));
        // E2 stores a charge's own amount, round(unit price x quantity, 2), in BalanceAmount.
        var total = checked((int)decimal.Round(cents * quantity, 0, MidpointRounding.AwayFromZero));
        var transaction = await _engine.InsertAsync(new EncounterTransaction
        {
            EncounterId = encounter.Id,
            Sequence = sequence,
            AccountingPeriodId = period.Id,
            Type = EncounterTransactionType.Charge,
            Status = SpecValidator.ParseEnum<EncounterTransactionStatus>(fixture.Status) ?? DefaultTransactionStatus(encounter),
            Category = EncounterTransactionCategory.Manual,
            IsReversed = false,
            BalanceAmount = total,
            PostedAtTimestamp = Now,
            CreatedAtTimestamp = Now,
            UpdatedAtTimestamp = Now,
            UserSource = "Seeder",
            Description = charge.GeneralDescription
        }, ct: ct);
        await _engine.InsertAsync(new EncounterTransactionChargeAttribute
        {
            EncounterTransactionId = transaction.Id, ChargeId = charge.Id, Hcpcs = code, Quantity = quantity, UnitPrice = cents,
            CreatedAtTimestamp = Now, UpdatedAtTimestamp = Now
        }, ct: ct);
        return transaction;
    }

    internal async Task<EncounterTransaction> AddCreditAsync(Encounter encounter, Payor payor, CreditSpec fixture,
        EncounterTransaction? charge, int sequence, CancellationToken ct)
    {
        var adjustment = SpecValidator.ParseEnum<CreditAdjustmentType>(fixture.Type) ?? CreditAdjustmentType.Payment;
        var credit = await EnsureCreditAsync(adjustment, fixture.Description, ct);
        var period = await EnsureAccountingPeriodAsync(encounter, ct);
        var cents = checked((int)decimal.Round(fixture.Amount * 100m, 0, MidpointRounding.AwayFromZero));

        var transaction = await _engine.InsertAsync(new EncounterTransaction
        {
            EncounterId = encounter.Id,
            Sequence = sequence,
            AccountingPeriodId = period.Id,
            Type = EncounterTransactionType.Credit,
            Status = SpecValidator.ParseEnum<EncounterTransactionStatus>(fixture.Status) ?? DefaultTransactionStatus(encounter),
            Category = EncounterTransactionCategory.Manual,
            IsReversed = false,
            // Like E2's manual posting, a credit stores its own amount; the ledger derives balances from it.
            BalanceAmount = cents,
            PostedAtTimestamp = Now,
            CreatedAtTimestamp = Now,
            UpdatedAtTimestamp = Now,
            UserSource = "Seeder",
            Description = credit.GeneralDescription ?? adjustment.ToString()
        }, ct: ct);
        var group = await _engine.InsertAsync(new EncounterTransactionCreditGroup
        {
            PostingType = charge is null ? EncounterTransactionCreditGroupPostingType.Bulk : EncounterTransactionCreditGroupPostingType.Line_Item,
            PostingSource = EncounterCreditPostingSource.Manual,
            ChosenPayorId = payor.Id,
            ChosenCreditId = credit.Id,
            EffectiveDate = encounter.DateOfServiceDate ?? Now.Date,
            TotalPaidAmount = adjustment == CreditAdjustmentType.Payment ? cents : 0,
            CreatedAtTimestamp = Now,
            UpdatedAtTimestamp = Now
        }, ct: ct);
        var serviceLine = charge is null ? null : await _engine.InsertAsync(new EncounterTransactionServiceLine
        {
            EncounterTransactionCreditGroupId = group.Id,
            EncounterChargeTransactionId = charge.Id,
            BilledAmount = charge.BalanceAmount ?? 0,
            CreatedAtTimestamp = Now,
            UpdatedAtTimestamp = Now
        }, ct: ct);
        var attribute = await _engine.InsertAsync(new EncounterTransactionCreditAttribute
        {
            EncounterTransactionId = transaction.Id,
            EncounterTransactionCreditGroupId = group.Id,
            ChargeEncounterTransactionId = charge?.Id,
            EncounterTransactionServiceLineId = serviceLine?.Id,
            CreditId = credit.Id,
            PayorId = payor.Id,
            Amount = cents,
            CreatedAtTimestamp = Now,
            UpdatedAtTimestamp = Now
        }, ct: ct);

        foreach (var rawCode in fixture.DenialCodes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var code = rawCode.Trim().ToUpperInvariant();
            var category = await _context.Db.Set<DenialCategory>().OrderBy(row => row.Id).FirstAsync(row => row.IsEnabled == true, ct);
            var denial = await BaselineLookups.EnsureAsync<DenialCode>(_context, _engine, row => row.Code!.ToUpper() == code,
                () => new DenialCode
                {
                    Code = code, Description = $"Seeded denial code {code}", DenialCategoryId = category.Id,
                    IsEnabled = true, IsZeroPaymentTriggered = false
                }, ct);
            await _engine.InsertAsync(new EncounterTransactionCreditAttributeDenialCode
            {
                EncounterTransactionCreditAttributeId = attribute.Id, DenialCodeId = denial.Id, CreatedAtTimestamp = Now, UpdatedAtTimestamp = Now
            }, ct: ct);
        }
        return transaction;
    }

    private async Task<AccountingPeriod> EnsureAccountingPeriodAsync(Encounter encounter, CancellationToken ct)
    {
        var date = encounter.DateOfServiceDate ?? Now.Date;
        var start = new DateTime(date.Year, date.Month, 1);
        // Like E2's AccountingPeriodMatcher, post to the open regular period covering the date, never an adjustment period.
        return await BaselineLookups.EnsureAsync<AccountingPeriod>(_context, _engine,
            row => row.ProviderId == encounter.ProviderId && row.IsOpen == true && row.AdjustmentForAccountingPeriodId == null &&
                row.StartDate <= date && row.EndDate >= date,
            () => new AccountingPeriod
            {
                ProviderId = encounter.ProviderId, Name = $"{start.Year:D4}{start.Month:D2}", StartDate = start,
                EndDate = start.AddMonths(1).AddDays(-1), IsOpen = true
            }, ct);
    }

    private async Task<Credit> EnsureCreditAsync(CreditAdjustmentType adjustment, string? description, CancellationToken ct)
    {
        var upper = description?.ToUpperInvariant();
        var name = description ?? adjustment.ToString().Replace('_', ' ');
        var creditType = await _context.Db.CreditTypes.OrderBy(row => row.Id).FirstAsync(row => row.IsEnabled == true, ct);
        return await BaselineLookups.EnsureAsync<Credit>(_context, _engine,
            row => row.IsEnabled == true && row.AdjustmentType == adjustment &&
                (upper == null || (row.GeneralDescription != null && row.GeneralDescription.ToUpper() == upper)),
            () => new Credit
            {
                GeneralDescription = name[..Math.Min(name.Length, 32)], BillingDescription = name[..Math.Min(name.Length, 32)],
                CreditTypeId = creditType.Id, AdjustmentType = adjustment, IsEnabled = true
            }, ct);
    }

    private Task AddTagAsync(Encounter encounter, string key, string value, CancellationToken ct) =>
        _engine.InsertAsync(new EncounterTag { EncounterId = encounter.Id, Key = key, Value = value, CreatedAtTimestamp = Now }, ct: ct);

    private static async Task<T> FindLookupAsync<T>(IQueryable<T> rows, string name, string field, CancellationToken ct) where T : class
    {
        var upper = name.ToUpperInvariant();
        return await rows.Where(row => EF.Property<string>(row, "Name").ToUpper() == upper)
                   .OrderBy(row => EF.Property<int>(row, "Id")).FirstOrDefaultAsync(ct)
            ?? throw new SeedValidationException("resolve_reference", typeof(T).Name, field,
                $"No reference row is named '{name}'.", "Use a name in the target database, such as the baseline lookups listed by 'schema'.");
    }

    private static uint Hash(string value) => BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static (UsStateCode State, string City, string County, string Zip, string AreaCode) Place(UsStateCode state) => state switch
    {
        UsStateCode.FL => (state, "Orlando", "Orange", "32801", "407"),
        UsStateCode.TX => (state, "Austin", "Travis", "78701", "512"),
        UsStateCode.CA => (state, "Sacramento", "Sacramento", "95814", "916"),
        UsStateCode.NC => (state, "Raleigh", "Wake", "27601", "919"),
        _ => (state, "Springfield", "Central", "62701", "217")
    };

    private static ProviderSpec Merge(ProviderSpec? root, ProviderSpec? instance)
    {
        var inherits = instance?.Name is null && instance?.Alias is null && instance?.Npi is null && instance?.Ein is null;
        return new(
            instance?.Name ?? (inherits ? root?.Name : null),
            instance?.State ?? root?.State,
            instance?.Npi ?? (inherits ? root?.Npi : null),
            instance?.Ein ?? (inherits ? root?.Ein : null),
            instance?.Alias ?? (inherits ? root?.Alias : null),
            instance?.Properties ?? (inherits ? root?.Properties : null));
    }

    private static PayorSpec Merge(PayorSpec? root, PayorSpec? instance)
    {
        var inherits = instance?.Name is null && instance?.Alias is null;
        return new(
            instance?.Name ?? (instance?.Alias is null ? root?.Name : null),
            instance?.Alias ?? (instance?.Name is null ? root?.Alias : null),
            instance?.State ?? root?.State,
            instance?.Properties ?? (inherits ? root?.Properties : null));
    }

    private static PatientSpec Merge(PatientSpec? root, PatientSpec? instance) => new(
        instance?.FirstName ?? root?.FirstName, instance?.LastName ?? root?.LastName,
        instance?.DateOfBirth ?? (instance?.Age is null ? root?.DateOfBirth : null),
        instance?.Age ?? root?.Age, instance?.Gender ?? root?.Gender, instance?.State ?? root?.State, instance?.Ssn ?? root?.Ssn);

}
