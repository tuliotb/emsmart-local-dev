using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterBuilder : EntityBuilderBase<Encounter>
{
    public EncounterBuilder(BuilderContext context)
        : base(context) { }

    public override Encounter BuildDefault()
    {
        var dateOfService = _faker.Date.Recent(FakerConstants.RecentDaysRange).SetKindUnspecified();
        var provider = _context.GetRandom<Provider>();
        var patient = _context.GetRandom<Patient>();
        var payor = _context.GetRandom<Payor>();

        var encounterNumber = $"{dateOfService.Year % 100:00}-E{_faker.Random.Number(0, 999999):000000}";

        return new Encounter
        {
            ProviderId = provider?.Id ?? 0,
            Provider = provider,
            PatientId = patient?.Id ?? 0,
            Patient = patient,
            PrimaryPayorId = payor?.Id,
            PrimaryPayor = payor,
            CurrentPayorId = payor?.Id,
            CurrentPayor = payor,
            TrackId = _context.GetRandom<Track>()?.Id,
            StepId = _context.GetRandom<Step>()?.Id,
            LevelOfServiceId = _context.GetRandom<LevelOfService>()?.Id,
            ResponseTypeId = _context.GetRandom<ResponseType>()?.Id,
            EncounterNumber = encounterNumber,
            EncounterSequence = _faker.Random.Number(FakerConstants.MinEncounterSequence, FakerConstants.MaxEncounterSequence),
            Status = _faker.Random.Enum<EncounterStatus>(),
            DateOfServiceDate = dateOfService,
            IncidentNumber = _faker.Random.Replace("######"),
            LoadedMileage = _faker.Random.Decimal(FakerConstants.MinLoadedMileage, FakerConstants.MaxLoadedMileage),
            TotalMileage = _faker.Random.Decimal(FakerConstants.MinMileage, FakerConstants.MaxMileage),
            IsBilledAsEmergency = _faker.Random.Bool(),
            IsMedicallyNecessary = _faker.Random.Bool(),
            IsInCollections = false,
            IsInDebtSetoff = false,
            IsInWageGarnishment = false,
            IsDoNotCloseEnabled = false,
            CreateTimestamp = DateTime.UtcNow.SetKindUnspecified(),
            OriginLocationId = _context.GetRandom<Location>()?.Id,
            DestinationLocationId = _context.GetRandom<Location>()?.Id,
            VehicleId = _context.GetRandom<Vehicle>()?.Id,
        };
    }

    public EncounterBuilder WithStatus(EncounterStatus status)
    {
        LazyInit();
        _entity!.Status = status;
        return this;
    }

    public EncounterBuilder WithProvider(Provider provider)
    {
        LazyInit();
        _entity!.ProviderId = provider.Id;
        _entity!.Provider = provider;
        return this;
    }

    public EncounterBuilder WithPatient(Patient patient)
    {
        LazyInit();
        _entity!.PatientId = patient.Id;
        _entity!.Patient = patient;
        return this;
    }

    public EncounterBuilder WithPrimaryPayor(Payor payor)
    {
        LazyInit();
        _entity!.PrimaryPayorId = payor.Id;
        _entity!.PrimaryPayor = payor;
        _entity!.CurrentPayorId = payor.Id;
        _entity!.CurrentPayor = payor;
        return this;
    }

    public EncounterBuilder WithResponseType(ResponseType responseType)
    {
        LazyInit();
        _entity!.ResponseTypeId = responseType.Id;
        _entity!.ResponseType = responseType;
        return this;
    }

    public EncounterBuilder WithHcpcsModifierOverride()
    {
        LazyInit();
        _entity!.HcpcsModifiers = _faker.Random.AlphaNumeric(2).ToUpper();
        return this;
    }

    public EncounterBuilder WithDateOfService(DateTime date)
    {
        LazyInit();
        _entity!.DateOfServiceDate = date.SetKindUnspecified();
        return this;
    }

    public EncounterBuilder WithEncounterSequence(int sequence)
    {
        LazyInit();
        _entity!.EncounterSequence = sequence;
        return this;
    }

    public EncounterBuilder WithEncounterNumber(string encounterNumber)
    {
        if (!EncounterNumberGenerator.IsValid(encounterNumber))
        {
            throw new ArgumentException("Encounter numbers must use the YY-E###### format.", nameof(encounterNumber));
        }

        LazyInit();
        _entity!.EncounterNumber = encounterNumber;
        return this;
    }

    public EncounterBuilder WithSeedIdentity(string seedIdentity, bool native = false)
    {
        LazyInit();
        var normalizedSeedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity(seedIdentity);
        _entity!.LegacySystem = native ? null : EncounterNumberGenerator.SeedLegacySystem;
        _entity.LegacyAccountId = normalizedSeedIdentity;
        _entity.EncounterNumber = EncounterNumberGenerator.Create(
            _entity.DateOfServiceDate ?? DateTime.UtcNow.SetKindUnspecified(),
            normalizedSeedIdentity);
        return this;
    }

    public EncounterBuilder WithLoadedMileage(decimal mileage)
    {
        LazyInit();
        _entity!.LoadedMileage = mileage;
        return this;
    }

    public EncounterBuilder WithLevelOfService(LevelOfService levelOfService)
    {
        LazyInit();
        _entity!.LevelOfServiceId = levelOfService.Id;
        _entity!.LevelOfService = levelOfService;
        return this;
    }

    public EncounterBuilder WithTrack(Track track)
    {
        LazyInit();
        _entity!.TrackId = track.Id;
        _entity!.Track = track;
        return this;
    }

    public EncounterBuilder WithTrackStepLastActionTimestamp(DateTime timestamp)
    {
        LazyInit();
        _entity!.TrackStepLastActionTimestamp = timestamp.SetKindUnspecified();
        return this;
    }

    public EncounterBuilder WithIsBilledAsEmergency(bool isBilledAsEmergency)
    {
        LazyInit();
        _entity!.IsBilledAsEmergency = isBilledAsEmergency;
        return this;
    }

    public EncounterBuilder WithIsMedicallyNecessary(bool isMedicallyNecessary)
    {
        LazyInit();
        _entity!.IsMedicallyNecessary = isMedicallyNecessary;
        return this;
    }

    /// <summary>
    /// Sets the step in the billing workflow.
    /// </summary>
    public EncounterBuilder WithStep(Step step)
    {
        LazyInit();
        _entity!.StepId = step.Id;
        _entity!.Step = step;
        return this;
    }

    /// <summary>
    /// Sets the attending additional provider (crew member).
    /// </summary>
    public EncounterBuilder WithAttendingAdditionalProvider(AdditionalProvider provider)
    {
        LazyInit();
        _entity!.AttendingAdditionalProviderId = provider.Id;
        _entity!.AttendingAdditionalProvider = provider;
        return this;
    }

    /// <summary>
    /// Sets the additional provider.
    /// </summary>
    public EncounterBuilder WithAdditionalProvider(AdditionalProvider provider)
    {
        LazyInit();
        _entity!.AdditionalProviderId = provider.Id;
        _entity!.AdditionalProvider = provider;
        return this;
    }

    /// <summary>
    /// Sets the intercepting agency additional provider.
    /// </summary>
    public EncounterBuilder WithInterceptingAgencyAdditionalProvider(AdditionalProvider provider)
    {
        LazyInit();
        _entity!.InterceptingAgencyAdditionalProviderId = provider.Id;
        _entity!.InterceptingAgencyAdditionalProvider = provider;
        return this;
    }

    /// <summary>
    /// Sets the reporting division location (for multi-division billing).
    /// </summary>
    public EncounterBuilder WithReportingDivisionLocation(Location location)
    {
        LazyInit();
        _entity!.ReportingDivisionLocationId = location.Id;
        _entity!.ReportingDivisionLocation = location;
        return this;
    }

    /// <summary>
    /// Sets the origin location (pickup point).
    /// </summary>
    public EncounterBuilder WithOriginLocation(Location location)
    {
        LazyInit();
        _entity!.OriginLocationId = location.Id;
        _entity!.OriginLocation = location;
        return this;
    }

    /// <summary>
    /// Sets the destination location (drop-off point).
    /// </summary>
    public EncounterBuilder WithDestinationLocation(Location location)
    {
        LazyInit();
        _entity!.DestinationLocationId = location.Id;
        _entity!.DestinationLocation = location;
        return this;
    }

    /// <summary>
    /// Sets the encounter group (for grouped encounters).
    /// </summary>
    public EncounterBuilder WithEncounterGroup(EncounterGroup encounterGroup)
    {
        LazyInit();
        _entity!.EncounterGroupId = encounterGroup.Id;
        _entity!.EncounterGroup = encounterGroup;
        return this;
    }

    /// <summary>
    /// Sets the provider unit (EMS unit/ambulance).
    /// </summary>
    public EncounterBuilder WithProviderUnit(ProviderUnit unit)
    {
        LazyInit();
        _entity!.UnitId = unit.Id;
        _entity!.ProviderUnit = unit;
        return this;
    }

    /// <summary>
    /// Sets the vehicle.
    /// </summary>
    public EncounterBuilder WithVehicle(Vehicle vehicle)
    {
        LazyInit();
        _entity!.VehicleId = vehicle.Id;
        _entity!.Vehicle = vehicle;
        return this;
    }

    /// <summary>
    /// Sets the cancel encounter reason (for cancelled encounters).
    /// </summary>
    public EncounterBuilder WithCancelEncounterReason(CancelEncounterReason reason)
    {
        LazyInit();
        _entity!.CancelEncounterReasonId = reason.Id;
        _entity!.CancelEncounterReason = reason;
        return this;
    }

    /// <summary>
    /// Create encounter diagnoses for this encounter with default settings.
    /// Uses EF navigation properties - call BEFORE Build()
    /// </summary>
    public EncounterBuilder WithDiagnoses(int count)
    {
        LazyInit();
        _entity!.EncounterDiagnoses = InitializeCollection(
            e => e.EncounterDiagnoses,
            (e, col) => e.EncounterDiagnoses = col
        );

        for (int i = 0; i < count; i++)
        {
            var diagnosisEntity = _context.GetRandom<Diagnosis>()
                ?? new DiagnosisBuilder(_context).BuildWithoutSave();

            if (diagnosisEntity.Id == 0)
            {
                _context.Register(diagnosisEntity);
            }

            var encounterDiagnosis = new EncounterDiagnosisBuilder(_context)
                .WithEncounter(_entity!)
                .WithDiagnosis(diagnosisEntity)
                .WithOrder(i + 1)
                .BuildWithoutSave();

            _entity!.EncounterDiagnoses.Add(encounterDiagnosis);
        }

        return this;
    }

    /// <summary>
    /// Adds multiple diagnoses with automatic sequencing.
    /// Order is set automatically starting from 1.
    /// </summary>
    /// <param name="configurations">Configuration actions for each diagnosis</param>
    /// <example>
    /// <code>
    /// encounter.WithDiagnoses(
    ///     d => d.WithDiagnosis(diagnosis1),
    ///     d => d.WithDiagnosis(diagnosis2),
    ///     d => d.WithDiagnosis(diagnosis3)
    /// )
    /// </code>
    /// </example>
    public EncounterBuilder WithDiagnoses(params Action<EncounterDiagnosisBuilder>[] configurations)
    {
        LazyInit();
        _entity!.EncounterDiagnoses = InitializeCollection(
            e => e.EncounterDiagnoses,
            (e, col) => e.EncounterDiagnoses = col
        );

        for (int i = 0; i < configurations.Length; i++)
        {
            var builder = new EncounterDiagnosisBuilder(_context)
                .WithEncounter(_entity!)
                .WithOrder(i + 1);
            configurations[i](builder);
            _entity!.EncounterDiagnoses.Add(builder.BuildWithoutSave());
        }

        return this;
    }

    /// <summary>
    /// Adds a primary diagnosis (Order = 1).
    /// </summary>
    /// <param name="configure">Configuration action for the primary diagnosis</param>
    /// <example>
    /// <code>
    /// encounter.WithPrimaryDiagnosis(d => d.WithDiagnosis(diagnosis1))
    /// </code>
    /// </example>
    public EncounterBuilder WithPrimaryDiagnosis(Action<EncounterDiagnosisBuilder> configure)
    {
        LazyInit();
        _entity!.EncounterDiagnoses = InitializeCollection(
            e => e.EncounterDiagnoses,
            (e, col) => e.EncounterDiagnoses = col
        );

        var builder = new EncounterDiagnosisBuilder(_context)
            .WithEncounter(_entity!)
            .WithOrder(1);
        configure(builder);
        _entity!.EncounterDiagnoses.Add(builder.BuildWithoutSave());

        return this;
    }

    /// <summary>
    /// Create encounter charges for this encounter with default settings.
    /// Uses EF navigation properties - call BEFORE Build()
    /// </summary>
    public EncounterBuilder WithCharges(int count)
    {
        LazyInit();
        _entity!.EncounterTransactions = InitializeCollection(
            e => e.EncounterTransactions,
            (e, col) => e.EncounterTransactions = col
        );

        var accountingPeriod = ResolveAccountingPeriod();

        for (int i = 0; i < count; i++)
        {
            // Get a random existing charge (created by BasicDataScenario)
            var charge = _context.GetRandom<Charge>();
            if (charge == null)
            {
                throw new InvalidOperationException(
                    "No charges found. Ensure BasicDataScenario runs first."
                );
            }

            // Create transaction without saving
            var transaction = new EncounterTransactionBuilder(_context)
                .WithEncounter(_entity!)
                .WithType(EncounterTransactionType.Charge)
                .WithSequence(i + 1)
                .WithAccountingPeriod(accountingPeriod)
                .BuildWithoutSave();

            // Initialize transaction's charge attributes collection
            transaction.EncounterTransactionChargeAttributes ??=
                new List<EncounterTransactionChargeAttribute>();

            // Create charge attribute without saving
            var chargeAttribute = new EncounterTransactionChargeAttributeBuilder(_context)
                .WithTransaction(transaction)
                .WithCharge(charge)
                .WithQuantity(1)
                .BuildWithoutSave();

            // Add charge attribute to transaction
            transaction.EncounterTransactionChargeAttributes.Add(chargeAttribute);

            // Add transaction to encounter
            _entity!.EncounterTransactions.Add(transaction);
        }

        return this;
    }

    /// <summary>
    /// Adds multiple charges with customization.
    /// Simplified version that creates transaction + charge attribute for each charge.
    /// </summary>
    /// <param name="configurations">Configuration actions for each charge attribute</param>
    /// <example>
    /// <code>
    /// encounter.WithCharges(
    ///     c => c.WithCharge(charge1).WithQuantity(1),
    ///     c => c.WithCharge(charge2).WithQuantity(2)
    /// )
    /// </code>
    /// </example>
    public EncounterBuilder WithCharges(params Action<EncounterTransactionChargeAttributeBuilder>[] configurations)
    {
        LazyInit();
        _entity!.EncounterTransactions = InitializeCollection(
            e => e.EncounterTransactions,
            (e, col) => e.EncounterTransactions = col
        );

        var accountingPeriod = ResolveAccountingPeriod();

        for (var i = 0; i < configurations.Length; i++)
        {
            var configure = configurations[i];

            // Create transaction
            var transaction = new EncounterTransactionBuilder(_context)
                .WithEncounter(_entity!)
                .WithType(EncounterTransactionType.Charge)
                .WithSequence(i + 1)
                .WithAccountingPeriod(accountingPeriod)
                .BuildWithoutSave();
            _entity!.EncounterTransactions.Add(transaction);

            // Create charge attribute
            var chargeBuilder = new EncounterTransactionChargeAttributeBuilder(_context)
                .WithTransaction(transaction);
            configure(chargeBuilder);

            transaction.EncounterTransactionChargeAttributes ??= new List<EncounterTransactionChargeAttribute>();
            transaction.EncounterTransactionChargeAttributes.Add(chargeBuilder.BuildWithoutSave());
        }

        return this;
    }

    /// <summary>
    /// Create encounter charges for this encounter
    /// Uses EF navigation properties - call BEFORE Build()
    /// </summary>
    public EncounterBuilder WithCharge(
        int sequence,
        Action<ChargeBuilder>? configureChargeBuilder = null,
        Action<EncounterTransactionChargeAttributeBuilder>? configureChargeAttribute = null)
    {
        LazyInit();

        _entity!.EncounterTransactions ??= [];
        var accountingPeriod = ResolveAccountingPeriod();

        var chargeBuilder = new ChargeBuilder(_context);

        configureChargeBuilder?.Invoke(chargeBuilder);

        var charge = chargeBuilder.BuildWithoutSave();

        // Create transaction without saving
        var transaction = new EncounterTransactionBuilder(_context)
            .WithEncounter(_entity!)
            .WithType(EncounterTransactionType.Charge)
            .WithSequence(sequence)
            .WithAccountingPeriod(accountingPeriod)
            .BuildWithoutSave();

        // Initialize transaction's charge attributes collection
        transaction.EncounterTransactionChargeAttributes ??= [];

        // Create charge attribute without saving
        var chargeAttributeBuilder = new EncounterTransactionChargeAttributeBuilder(_context)
            .WithTransaction(transaction)
            .WithCharge(charge)
            .WithQuantity(1);

        configureChargeAttribute?.Invoke(chargeAttributeBuilder);

        var chargeAttribute = chargeAttributeBuilder.BuildWithoutSave();

        // Add charge attribute to transaction
        transaction.EncounterTransactionChargeAttributes.Add(chargeAttribute);

        // Add transaction to encounter
        _entity!.EncounterTransactions.Add(transaction);

        return this;
    }

    /// <summary>
    /// Creates posted charge transactions with specific balance amounts.
    /// Each tuple specifies: (balanceAmountInCents, optionalPartialCreditAmountInCents)
    /// </summary>
    /// <remarks>
    /// This method creates:
    /// - Posted charge transactions with specific balance amounts
    /// - EncounterTransactionChargeAttribute for each charge
    /// - Optional partial credit transactions (to test remaining balance scenarios)
    ///
    /// Example: Create 2 charges, one with partial credit:
    /// .WithPostedCharges(
    ///     (10000, null),     // $100 charge, no credits applied
    ///     (20000, 5000)      // $200 charge, $50 credit applied (remaining: $150)
    /// )
    /// </remarks>
    /// <param name="charges">Tuples of (balanceAmountInCents, partialCreditAmountInCents?)</param>
    public EncounterBuilder WithPostedCharges(params (int balanceAmount, int? partialCreditAmount)[] charges)
    {
        LazyInit();
        _entity!.EncounterTransactions = InitializeCollection(
            e => e.EncounterTransactions,
            (e, col) => e.EncounterTransactions = col
        );

        var accountingPeriod = ResolveAccountingPeriod();

        for (int i = 0; i < charges.Length; i++)
        {
            var (balanceAmount, partialCreditAmount) = charges[i];

            // Get a random existing charge (created by BasicDataScenario)
            var charge = _context.GetRandom<Charge>();
            if (charge == null)
            {
                throw new InvalidOperationException(
                    "No charges found. Ensure BasicDataScenario runs first."
                );
            }

            // Create posted charge transaction
            var chargeTransaction = new EncounterTransactionBuilder(_context)
                .AsPostedCharge(balanceAmount)
                .WithSequence(i + 1)
                .WithEncounter(_entity!)
                .WithAccountingPeriod(accountingPeriod)
                .BuildWithoutSave();

            // Initialize transaction's charge attributes collection
            chargeTransaction.EncounterTransactionChargeAttributes ??=
                new List<EncounterTransactionChargeAttribute>();

            // Create charge attribute
            var chargeAttribute = new EncounterTransactionChargeAttributeBuilder(_context)
                .WithTransaction(chargeTransaction)
                .WithCharge(charge)
                .WithQuantity(1)
                .BuildWithoutSave();

            chargeTransaction.EncounterTransactionChargeAttributes.Add(chargeAttribute);
            _entity!.EncounterTransactions.Add(chargeTransaction);

            // Create partial credit if specified
            if (partialCreditAmount.HasValue && partialCreditAmount.Value > 0)
            {
                // Get a random credit entity (created by scenario or BasicDataScenario)
                var credit = _context.GetRandom<Credit>();
                if (credit == null)
                {
                    throw new InvalidOperationException(
                        "No credits found. Ensure credits are created before calling WithPostedCharges()."
                    );
                }

                // Get the primary payor from the encounter
                if (_entity!.PrimaryPayor == null)
                {
                    throw new InvalidOperationException(
                        "Encounter must have a primary payor set via WithPrimaryPayor() before calling WithPostedCharges() with credits."
                    );
                }

                // Create credit group (required for all credit attributes)
                var creditGroup = new EncounterTransactionCreditGroupBuilder(_context)
                    .AsBulkPosting(partialCreditAmount.Value)
                    .BuildWithoutSave();

                // Initialize credit group's attributes collection
                creditGroup.EncounterTransactionCreditAttributes ??=
                    new List<EncounterTransactionCreditAttribute>();

                var creditTransaction = new EncounterTransactionBuilder(_context)
                    .AsPostedCredit(partialCreditAmount.Value)
                    .WithSequence(charges.Length + i + 1)
                    .WithEncounter(_entity!)
                    .WithAccountingPeriod(accountingPeriod)
                    .BuildWithoutSave();

                // Initialize credit attributes collection
                creditTransaction.EncounterTransactionCreditAttributes ??=
                    new List<EncounterTransactionCreditAttribute>();

                // Create credit attribute linking to the charge, credit, payor, and credit group
                var creditAttribute = new EncounterTransactionCreditAttributeBuilder(_context)
                    .WithTransaction(creditTransaction)
                    .WithChargeTransaction(chargeTransaction)
                    .WithCredit(credit)
                    .WithPayor(_entity!.PrimaryPayor)
                    .WithCreditGroup(creditGroup)
                    .WithAmount(partialCreditAmount.Value)
                    .BuildWithoutSave();

                creditTransaction.EncounterTransactionCreditAttributes.Add(creditAttribute);
                creditGroup.EncounterTransactionCreditAttributes.Add(creditAttribute);
                _entity!.EncounterTransactions.Add(creditTransaction);
            }
        }

        return this;
    }

    /// <summary>
    /// Adds multiple notes with customization.
    /// </summary>
    /// <param name="configurations">Configuration actions for each note</param>
    /// <example>
    /// <code>
    /// encounter.WithNotes(
    ///     n => n.WithNote("Patient unresponsive"),
    ///     n => n.WithNote("Administered oxygen"),
    ///     n => n.WithEligibilityVerificationCategory().WithNote("Eligible: NO")
    /// )
    /// </code>
    /// </example>
    public EncounterBuilder WithNotes(params Action<EncounterNoteBuilder>[] configurations)
    {
        LazyInit();
        _entity!.EncounterNotes = InitializeCollection(
            e => e.EncounterNotes,
            (e, col) => e.EncounterNotes = col
        );

        foreach (var configure in configurations)
        {
            var builder = new EncounterNoteBuilder(_context)
                .WithEncounter(_entity!);
            configure(builder);
            _entity!.EncounterNotes.Add(builder.BuildWithoutSave());
        }

        return this;
    }

    /// <summary>
    /// Add an encounter note to this encounter
    /// Uses EF navigation properties - call BEFORE Build()
    /// </summary>
    public EncounterBuilder WithNote(Action<EncounterNoteBuilder>? configure = null)
    {
        LazyInit();

        // Initialize collection if null
        _entity!.EncounterNotes ??= [];

        // Create note builder and optionally configure it
        var noteBuilder = new EncounterNoteBuilder(_context);
        configure?.Invoke(noteBuilder);

        // Build without saving (parent will handle saving)
        var note = noteBuilder.BuildWithoutSave();

        // Set the encounter reference
        note.EncounterId = _entity!.Id;
        note.Encounter = _entity;

        // Add to collection
        _entity!.EncounterNotes.Add(note);

        return this;
    }

    public override async Task<Encounter> Build()
    {
        LazyInit();

        // Validate required fields
        // EF can fix up generated FK values when the related entity is pending in the
        // same explicit batch, so navigation presence is the required invariant here.
        if (_entity!.Provider == null)
        {
            throw new InvalidOperationException(
                "Provider must be set using WithProvider() before calling Build()"
            );
        }

        if (_entity!.Patient == null)
        {
            throw new InvalidOperationException(
                "Patient must be set using WithPatient() before calling Build()"
            );
        }

        await EnsureUniqueEncounterSequence();

        return await base.Build();
    }

    private async Task EnsureUniqueEncounterSequence()
    {
        var serviceDate = _entity!.DateOfServiceDate ?? DateTime.UtcNow.Date.SetKindUnspecified();
        _entity.DateOfServiceDate = serviceDate;

        var yearStart = new DateTime(serviceDate.Year, 1, 1);
        var nextYearStart = yearStart.AddYears(1);
        var sequence = _entity.EncounterSequence ?? FakerConstants.MinEncounterSequence;

        while (await EncounterSequenceExists(sequence, yearStart, nextYearStart))
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            sequence++;
            if (sequence > FakerConstants.MaxEncounterSequence)
            {
                sequence = FakerConstants.MinEncounterSequence;
            }
        }

        _entity.EncounterSequence = sequence;
    }

    private async Task<bool> EncounterSequenceExists(int sequence, DateTime yearStart, DateTime nextYearStart)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        if (_context.DbContext is DbContext dbContext)
        {
            var trackedCollision = dbContext.ChangeTracker.Entries<Encounter>()
                .Any(entry =>
                    !ReferenceEquals(entry.Entity, _entity) &&
                    entry.State != EntityState.Deleted &&
                    entry.Entity.EncounterSequence == sequence &&
                    entry.Entity.DateOfServiceDate >= yearStart &&
                    entry.Entity.DateOfServiceDate < nextYearStart);

            if (trackedCollision)
            {
                return true;
            }
        }

        return await _context.DbContext.Encounters
            .AsNoTracking()
            .AnyAsync(e =>
                e.EncounterSequence == sequence &&
                e.DateOfServiceDate >= yearStart &&
                e.DateOfServiceDate < nextYearStart,
                _context.CancellationToken);
    }

    private AccountingPeriod ResolveAccountingPeriod()
    {
        var accountingPeriod = _context.GetRandom<AccountingPeriod>();
        if (accountingPeriod != null)
        {
            return accountingPeriod;
        }

        var provider = _entity!.Provider ?? _context.GetRandom<Provider>();
        if (provider == null)
        {
            throw new InvalidOperationException(
                "Provider must be set before creating accounting periods for encounter transactions.");
        }

        accountingPeriod = new AccountingPeriodBuilder(_context)
            .WithProvider(provider)
            .Open()
            .BuildWithoutSave();

        _context.Register(accountingPeriod);

        return accountingPeriod;
    }

    #region Named Configuration Presets

    /// <summary>
    /// Applies Medicare encounter defaults for testing Post-Approval billing rules.
    /// </summary>
    /// <remarks>
    /// This preset configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Loaded Mileage: Random between 10-40 miles</description></item>
    ///   <item><description>Primary Diagnosis: Random diagnosis</description></item>
    ///   <item><description>Secondary Diagnoses: 3 random diagnoses</description></item>
    ///   <item><description>Charges: 5 random charges</description></item>
    /// </list>
    /// <para>
    /// You can override any setting by chaining additional methods after calling this preset.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyMedicareDefaults()
    ///     .WithProvider(specificProvider)
    ///     .WithLoadedMileage(45m)
    ///     .Build();
    /// </code>
    /// </example>
    public async Task<EncounterBuilder> ApplyMedicareDefaults()
    {
        LazyInit();

        // Get diagnoses from context
        var primaryDiagnosis = await _context.GetRandomOrCreate<Diagnosis>();
        var secondaryDiagnoses = await _context.CreateMany<Diagnosis>(3);

        // Get charges from context
        var charges = await _context.CreateMany<Charge>(5);

        return this
            .WithStatus(EncounterStatus.Approved)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithLoadedMileage(_faker.Random.Decimal(10, 40))
            .WithPrimaryDiagnosis(d => d.WithDiagnosis(primaryDiagnosis))
            .WithDiagnoses(
                d => d.WithDiagnosis(secondaryDiagnoses[0]),
                d => d.WithDiagnosis(secondaryDiagnoses[1]),
                d => d.WithDiagnosis(secondaryDiagnoses[2])
            )
            .WithCharges(
                c => c.WithCharge(charges[0]),
                c => c.WithCharge(charges[1]),
                c => c.WithCharge(charges[2]),
                c => c.WithCharge(charges[3]),
                c => c.WithCharge(charges[4])
            );
    }

    /// <summary>
    /// Applies emergency encounter defaults for testing urgent care scenarios.
    /// </summary>
    /// <remarks>
    /// This preset configures:
    /// <list type="bullet">
    ///   <item><description>Status: New</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Loaded Mileage: Random between 5-25 miles</description></item>
    /// </list>
    /// <para>
    /// Designed for emergency scenarios requiring immediate response.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyEmergencyDefaults()
    ///     .WithResponseType(emergencyResponse)
    ///     .WithLevelOfService(als)
    ///     .Build();
    /// </code>
    /// </example>
    public EncounterBuilder ApplyEmergencyDefaults()
    {
        return this
            .WithStatus(EncounterStatus.New)
            .WithIsBilledAsEmergency(true)
            .WithLoadedMileage(_faker.Random.Decimal(5, 25));
    }

    /// <summary>
    /// Applies Post-Approval billing rule test defaults.
    /// </summary>
    /// <remarks>
    /// Configures encounter ready for Post-Approval billing rules processing:
    /// <list type="bullet">
    ///   <item><description>Status: Approved (required for Post-Approval)</description></item>
    ///   <item><description>3 random diagnoses with primary diagnosis</description></item>
    ///   <item><description>5 random charges</description></item>
    ///   <item><description>Note: "Eligible: YES" (eligibility verification category)</description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyPostApprovalDefaults()
    ///     .WithProvider(provider)
    ///     .Build();
    /// </code>
    /// </example>
    public async Task<EncounterBuilder> ApplyPostApprovalDefaults()
    {
        LazyInit();

        var diagnoses = await GetExistingOrCreate<Diagnosis>(3);
        var charges = await GetExistingOrCreate<Charge>(5);

        return this
            .WithStatus(EncounterStatus.Approved)
            .WithPrimaryDiagnosis(d => d.WithDiagnosis(diagnoses[0]))
            .WithDiagnoses(
                d => d.WithDiagnosis(diagnoses[1]),
                d => d.WithDiagnosis(diagnoses[2])
            )
            .WithCharges(
                c => c.WithCharge(charges[0]),
                c => c.WithCharge(charges[1]),
                c => c.WithCharge(charges[2]),
                c => c.WithCharge(charges[3]),
                c => c.WithCharge(charges[4])
            )
            .WithNote(n => n
                .WithEligibilityVerificationCategory()
                .WithNote("Eligible: YES"));
    }

    /// <summary>
    /// Applies Post-Eligibility billing rule test defaults.
    /// </summary>
    /// <remarks>
    /// Configures encounter ready for Post-Eligibility billing rules:
    /// <list type="bullet">
    ///   <item><description>Status: New</description></item>
    ///   <item><description>Note: "Eligible: NO" (eligibility verification category)</description></item>
    ///   <item><description>Charges: 2 random charges (minimal)</description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyPostEligibilityDefaults()
    ///     .WithProvider(provider)
    ///     .WithPatient(patient)
    ///     .Build();
    /// </code>
    /// </example>
    public async Task<EncounterBuilder> ApplyPostEligibilityDefaults()
    {
        LazyInit();

        var charges = await GetExistingOrCreate<Charge>(2);

        return this
            .WithStatus(EncounterStatus.New)
            .WithCharges(
                c => c.WithCharge(charges[0]),
                c => c.WithCharge(charges[1])
            )
            .WithNote(n => n
                .WithEligibilityVerificationCategory()
                .WithNote("Eligible: NO"));
    }

    /// <summary>
    /// Applies Post-Creation billing rule test defaults.
    /// </summary>
    /// <remarks>
    /// Configures encounter ready for Post-Creation billing rules:
    /// <list type="bullet">
    ///   <item><description>Status: New (required for Post-Creation)</description></item>
    ///   <item><description>3 random diagnoses</description></item>
    ///   <item><description>5 random charges</description></item>
    /// </list>
    /// <para>
    /// Post-Creation rules run automatically when encounters are created.
    /// Similar to Post-Approval but without eligibility verification note.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyPostCreationDefaults()
    ///     .WithProvider(provider)
    ///     .WithPatient(patient)
    ///     .Build();
    /// </code>
    /// </example>
    public async Task<EncounterBuilder> ApplyPostCreationDefaults()
    {
        LazyInit();

        var diagnoses = await GetExistingOrCreate<Diagnosis>(3);
        var charges = await GetExistingOrCreate<Charge>(5);

        return this
            .WithStatus(EncounterStatus.New)
            .WithDiagnoses(
                d => d.WithDiagnosis(diagnoses[0]),
                d => d.WithDiagnosis(diagnoses[1]),
                d => d.WithDiagnosis(diagnoses[2])
            )
            .WithCharges(
                c => c.WithCharge(charges[0]),
                c => c.WithCharge(charges[1]),
                c => c.WithCharge(charges[2]),
                c => c.WithCharge(charges[3]),
                c => c.WithCharge(charges[4])
            );
    }

    private async Task<List<TEntity>> GetExistingOrCreate<TEntity>(int count)
        where TEntity : class
    {
        var existing = _context.GetCreated<TEntity>();
        if (existing.Count >= count)
        {
            return existing.Take(count).ToList();
        }

        var created = await _context.CreateMany<TEntity>(count - existing.Count);
        return existing.Concat(created).Take(count).ToList();
    }

    #endregion
}
