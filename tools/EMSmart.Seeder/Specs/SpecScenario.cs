using System.Text.Json;
using EMSmart.Seeder.Model;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.Specs;

internal sealed class SpecScenario(BuilderContext context, SeedSpec spec) : ModelSeedScenario(context)
{
    private DbContext Db => (DbContext)Context.DbContext;
    private readonly Dictionary<PatientSpec, Patient> _patients = new();

    public override string Name => $"spec-{spec.Key}";
    public override string Description => "Seed fixtures from a declarative JSON spec.";
    protected override string SeedIdentityPrefix => SpecValidator.IdentityPrefix + spec.Key;
    protected override string? IdentitySeparator => SpecValidator.IdentitySeparator;

    protected override async Task PrepareAsync(SeedRunContext context, CancellationToken cancellationToken)
    {
        // LegacyAccountId is not unique in E2. Serialize Seeder operations on the
        // same spec so concurrent upserts cannot both create its encounters.
        await Db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({SeedIdentityPrefix}, 0))", cancellationToken);
        _patients.Clear();
    }

    protected override async Task SeedAsync(SeedRunContext run, CancellationToken ct)
    {
        var links = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < spec.Encounters.Count; i++)
        {
            var fixture = spec.Encounters[i];
            var identity = SpecValidator.Identity(spec.Key, fixture, i);
            if (run.Mode == SeedRunMode.Append)
            {
                identity = AppendIdentity(identity, run.RunKey);
            }

            var patientSpec = Merge(spec.Patient, fixture.Patient);
            var existing = await Context.DbContext.Encounters.Include(e => e.Patient).Include(e => e.Provider)
                .Include(e => e.PrimaryPayor)
                .SingleOrDefaultAsync(e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem &&
                    e.LegacyAccountId == identity, ct);

            if (existing?.Patient is { } existingPatient)
            {
                _patients.TryAdd(patientSpec, existingPatient);
            }

            var encounter = existing ?? await CreateEncounterAsync(identity, fixture, patientSpec, ct);
            Context.Register(encounter);
            Context.RecordEncounterProcessed(created: existing is null);
            if (encounter.Provider is { } provider)
            {
                links.TryAdd("provider", provider);
                Context.Register(provider);
            }
            if (encounter.Patient is { } patient)
            {
                links.TryAdd("patient", patient);
                Context.Register(patient);
            }
            if (encounter.PrimaryPayor is { } payor)
            {
                links.TryAdd("payor", payor);
                Context.Register(payor);
            }

            links.Add(SpecValidator.GetEncounterKey(fixture, i), encounter);
            if (spec.Encounters.Count == 1)
            {
                links.Add("encounter", encounter);
            }
        }

        if (spec.Encounters.Count == 0)
        {
            if (spec.Provider is not null)
            {
                links.Add("provider", await EnsureProviderAsync(spec.Provider, ct));
            }
            if (spec.Payor is not null)
            {
                links.Add("payor", await EnsurePayorAsync(spec.Payor, ct));
            }
            if (spec.Patient is not null)
            {
                links.Add("patient", await EnsurePatientAsync(spec.Patient, ct));
            }
        }

        foreach (var entity in spec.Entities)
        {
            var parents = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var (foreignKey, reference) in SpecValidator.ReadLinks(entity, entity.Key ?? entity.Type))
            {
                if (!links.TryGetValue(reference, out var parent))
                {
                    throw SpecValidator.Error("entities.linkTo", $"Link '{reference}' did not resolve to a seeded row.");
                }
                parents.Add(foreignKey ?? reference, parent);
            }

            var row = run.Mode == SeedRunMode.Append
                ? null : await Engine.FindEntityAsync(entity.Type, entity.Values, parents, ct);
            if (row is null)
            {
                row = await Engine.CreateEntityAsync(entity.Type, entity.Values, parents, ct);
            }
            else
            {
                Context.Register(row);
            }

            if (entity.Key is { } key)
            {
                links.Add(key, row);
            }
        }
    }

    private string AppendIdentity(string identity, string runKey)
    {
        var suffix = ":a" + runKey[..6];
        if (identity.Length + suffix.Length <= 32)
        {
            return identity + suffix;
        }

        throw SpecValidator.Error("key", "The seed identity has no room for the append suffix. Shorten the spec or encounter key.");
    }

    private async Task<Encounter> CreateEncounterAsync(string identity, EncounterSpec fixture, PatientSpec patientSpec, CancellationToken ct)
    {
        var provider = await EnsureProviderAsync(Merge(spec.Provider, fixture.Provider), ct);
        var payors = new List<Payor>();
        if (fixture.Payors.Count > 0)
        {
            foreach (var payorSpec in fixture.Payors)
            {
                payors.Add(await EnsurePayorAsync(payorSpec, ct));
            }
        }
        else
        {
            payors.Add(await EnsurePayorAsync(Merge(spec.Payor, fixture.Payor), ct));
        }
        var payor = payors[0];
        var patient = await EnsurePatientAsync(patientSpec, ct);

        var response = FindLookup(Context.GetCreated<ResponseType>(), row => row.Name,
            fixture.ResponseType ?? "Emergency", "responseType");
        var level = FindLookup(Context.GetCreated<LevelOfService>(), row => row.Name,
            fixture.LevelOfService ?? "BLS", "levelOfService");
        var track = FindLookup(Context.GetCreated<Track>(), row => row.Name,
            fixture.Track ?? "Standard Track", "track");
        var serviceDate = fixture.DateOfService?.ToDateTime(TimeOnly.MinValue) ?? Now.Date;
        var builder = new EncounterBuilder(Context)
            .WithProvider(provider).WithPrimaryPayor(payor).WithPatient(patient)
            .WithDateOfService(serviceDate).WithSeedIdentity(identity)
            .WithStatus(SpecValidator.ParseEnum<EncounterStatus>(fixture.Status) ?? EncounterStatus.New)
            .WithResponseType(response).WithLevelOfService(level).WithTrack(track)
            .WithLoadedMileage(fixture.Mileage ?? 0);
        if (fixture.Step is { } name)
        {
            builder.WithStep(FindLookup(Context.GetCreated<Step>(), row => row.Name, name, "step"));
        }

        var encounter = builder.BuildWithoutSave();
        if (fixture.Step is null)
        {
            encounter.StepId = Context.GetCreated<TrackStepConfiguration>().Where(row => row.TrackId == track.Id)
                .OrderBy(row => row.Order).Select(row => row.StepId).FirstOrDefault();
        }
        if (fixture.EncounterNumber is not null)
        {
            encounter.EncounterNumber = fixture.EncounterNumber;
        }
        encounter.CreateTimestamp = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified);
        if (encounter.Status == EncounterStatus.Approved)
        {
            encounter.ApprovedDateTime = encounter.CreateTimestamp;
        }
        Engine.ApplyOverrides(encounter, SpecValidator.MappedProperties(fixture));
        await builder.Build();
        if (SpecValidator.ReadBadDebtBalance(fixture) is { } badDebtBalance)
        {
            await AddTagAsync(encounter, SpecValidator.BadDebtBalanceTag, badDebtBalance, ct);
        }

        var effectivePayor = encounter.PrimaryPayor ?? payor;
        await new EncounterPayorBuilder(Context).WithEncounter(encounter).WithPayor(effectivePayor).WithOrder(1).Build();
        for (var p = 1; p < payors.Count; p++)
        {
            await new EncounterPayorBuilder(Context).WithEncounter(encounter).WithPayor(payors[p]).WithOrder(p + 1).Build();
        }

        if (fixture.ChiefComplaint is { } complaint)
        {
            await Engine.CreateEntityAsync(nameof(EncounterNarrative),
                Values((nameof(EncounterNarrative.Narrative), complaint)), Link(encounter), ct);
        }

        foreach (var note in fixture.Notes)
        {
            var category = await EnsureCategoryAsync(note.Category, ct);
            var row = await new EncounterNoteBuilder(Context).WithEncounter(encounter).WithCategory(category)
                .WithNote(note.Body).WithCreatedBy("seeder").WithCreatedAt(Now).Build();
            if (note.IsPinned)
            {
                // E2 stores no pin flag on encounter notes. Store the fixture
                // marker as an encounter tag keyed by the numeric note ID.
                await AddTagAsync(encounter, SpecValidator.PinTagPrefix + row.Id, "true", ct);
            }
        }

        for (var i = 0; i < fixture.Diagnoses.Count; i++)
        {
            var diagnosis = await EnsureDiagnosisAsync(fixture.Diagnoses[i], ct);
            await new EncounterDiagnosisBuilder(Context).WithEncounter(encounter).WithDiagnosis(diagnosis).WithOrder(i + 1).Build();
        }

        var chargeTransactions = new List<EncounterTransaction>(fixture.Charges.Count);
        var chargesByKey = new Dictionary<string, EncounterTransaction>(StringComparer.OrdinalIgnoreCase);
        var runningBalance = 0;
        var nextSequence = 1;
        for (var i = 0; i < fixture.Charges.Count; i++)
        {
            var (tx, chargeTotal) = await AddChargeAsync(encounter, encounter.Provider ?? provider, fixture.Charges[i], nextSequence++, ct);
            runningBalance += chargeTotal;
            chargeTransactions.Add(tx);
            if (fixture.Charges[i].Key is { } chargeKey)
            {
                chargesByKey[chargeKey] = tx;
            }
        }

        for (var i = 0; i < fixture.Credits.Count; i++)
        {
            var creditFixture = fixture.Credits[i];
            var targetCharge = creditFixture.ChargeKey is { } key
                ? chargesByKey[key]
                : chargeTransactions.FirstOrDefault();
            var creditPayor = creditFixture.Payor is not null
                ? await EnsurePayorAsync(creditFixture.Payor, ct)
                : effectivePayor;
            runningBalance = await AddCreditAsync(
                encounter, encounter.Provider ?? provider, creditPayor, creditFixture, targetCharge, runningBalance, nextSequence++, ct);
        }

        foreach (var tag in fixture.Tags.Distinct(StringComparer.Ordinal))
        {
            await AddTagAsync(encounter, tag, tag, ct);
        }

        return encounter;
    }

    private async Task<Provider> EnsureProviderAsync(ProviderSpec fixture, CancellationToken ct)
    {
        var name = fixture.Name ?? fixture.Alias ?? $"Seed {spec.Key} Provider";
        var state = SpecValidator.ParseEnum<UsStateCode>(fixture.State);
        var provider = await Context.DbContext.Providers.OrderBy(row => row.Id).FirstOrDefaultAsync(
            row => (row.DisplayName == name || row.LegalName == name ||
                    (fixture.Alias != null && row.ProviderAliases.Any(alias => alias.Alias == fixture.Alias)) ||
                    (fixture.Npi != null && row.Npi == fixture.Npi)) &&
                (state == null || (row.PhysicalState == state && row.RemittanceState == state)) &&
                (fixture.Npi == null || row.Npi == fixture.Npi) &&
                (fixture.Ein == null || row.FederalTaxId == fixture.Ein), ct);
        if (provider is null)
        {
            var builder = new ProviderBuilder(Context).WithLegalName(name).WithDisplayName(name).WithStatus(ProviderStatus.Active);
            provider = builder.BuildWithoutSave();
            provider.PhysicalState = state ?? provider.PhysicalState;
            provider.RemittanceState = state ?? provider.RemittanceState;
            provider.Npi = fixture.Npi ?? provider.Npi;
            provider.FederalTaxId = fixture.Ein ?? provider.FederalTaxId;
            Engine.ApplyOverrides(provider, null);
            await builder.Build();
        }

        Context.Register(provider);
        if (fixture.Alias is { } alias && !await Context.DbContext.GetDbSet<ProviderAlias>()
                .AnyAsync(row => row.ProviderId == provider.Id && row.Alias == alias, ct))
        {
            await Engine.CreateEntityAsync(nameof(ProviderAlias), Values((nameof(ProviderAlias.Alias), alias)), Link(provider), ct);
        }
        return provider;
    }

    internal async Task<Payor> EnsurePayorAsync(PayorSpec fixture, CancellationToken ct)
    {
        var state = SpecValidator.ParseEnum<UsStateCode>(fixture.State);
        var alias = fixture.Alias ?? (fixture.Name is null ? "SelfPay" : null);
        var typeName = alias is null ? null : SpecValidator.PayorTypeName(alias);
        var upperTypeName = typeName?.ToUpperInvariant();
        var payors = Context.DbContext.Payors.OrderBy(row => row.Id);
        Payor? payor;
        if (fixture.Name is { } name)
        {
            var upper = name.ToUpperInvariant();
            payor = await payors.FirstOrDefaultAsync(
                row => row.InternalName!.ToUpper() == upper || row.ExternalName!.ToUpper() == upper, ct);
        }
        else
        {
            payor = await payors.FirstOrDefaultAsync(row => row.PayorType!.Name!.ToUpper() == upperTypeName &&
                (state == null || row.PrimaryState == state), ct);
        }

        if (payor is not null)
        {
            Context.Register(payor);
            return payor;
        }

        var internalName = fixture.Name;
        if (internalName is null)
        {
            internalName = state is null ? (typeName == "Self-Pay" ? "BILL PATIENT" : upperTypeName!) : $"{state} {upperTypeName}";
            var upperInternal = internalName.ToUpperInvariant();
            var existingByName = await payors.FirstOrDefaultAsync(
                row => row.InternalName != null && row.InternalName.ToUpper() == upperInternal, ct);
            if (existingByName is not null)
            {
                if (state is null || existingByName.PrimaryState == state)
                {
                    Context.Register(existingByName);
                    return existingByName;
                }
                internalName = $"{state} {internalName}";
            }
        }
        var type = typeName is null ? null : await Context.DbContext.PayorTypes.OrderBy(row => row.Id)
            .FirstOrDefaultAsync(row => row.Name!.ToUpper() == upperTypeName, ct) ??
            await new PayorTypeBuilder(Context).WithName(typeName).Build();

        var builder = new PayorBuilder(Context).WithInternalName(internalName).WithExternalName(fixture.Name ?? internalName);
        if (type is not null)
        {
            builder.WithPayorType(type);
        }
        payor = builder.BuildWithoutSave();
        payor.PrimaryState = state ?? payor.PrimaryState;
        payor.IsEnabled = true;
        if (type is not null)
        {
            payor.IsSelfPay = typeName == "Self-Pay";
        }
        Engine.ApplyOverrides(payor, null);
        return await builder.Build();
    }

    private async Task<Patient> EnsurePatientAsync(PatientSpec fixture, CancellationToken ct)
    {
        if (_patients.TryGetValue(fixture, out var existing))
        {
            return existing;
        }

        var builder = new PatientBuilder(Context);
        if (SpecValidator.ParseEnum<UsStateCode>(fixture.State) is { } state)
        {
            builder.WithResidenceState(state);
        }
        var patient = builder.BuildWithoutSave();
        patient.FirstName = fixture.FirstName ?? patient.FirstName;
        patient.LastName = fixture.LastName ?? patient.LastName;
        patient.BirthDate = fixture.DateOfBirth?.ToDateTime(TimeOnly.MinValue) ??
            (fixture.Age is int age ? DateTime.SpecifyKind(Now.Date.AddYears(-age), DateTimeKind.Unspecified) : patient.BirthDate);
        patient.Gender = SpecValidator.ParseEnum<Gender>(fixture.Gender) ?? patient.Gender;
        patient.SSN = fixture.Ssn ?? patient.SSN;
        Engine.ApplyOverrides(patient, null);
        await builder.Build();
        _patients.Add(fixture, patient);
        return patient;
    }

    private async Task<EncounterNoteCategory> EnsureCategoryAsync(string? name, CancellationToken ct)
    {
        var categories = Context.GetCreated<EncounterNoteCategory>();
        if (name is null)
        {
            return categories.OrderBy(category => category.Id).First();
        }
        var existing = categories.FirstOrDefault(category => string.Equals(category.Name, name, StringComparison.OrdinalIgnoreCase));
        return existing ?? (EncounterNoteCategory)await Engine.CreateEntityAsync(nameof(EncounterNoteCategory),
            Values((nameof(EncounterNoteCategory.Name), name), (nameof(EncounterNoteCategory.IsEnabled), true)), ct: ct);
    }

    private async Task<Diagnosis> EnsureDiagnosisAsync(string value, CancellationToken ct)
    {
        var upper = value.ToUpperInvariant();
        var existing = await Context.DbContext.Diagnoses.OrderBy(row => row.Id).FirstOrDefaultAsync(
            row => row.Icd10Code!.ToUpper() == upper || row.Description!.ToUpper() == upper, ct);
        if (existing is not null)
        {
            return existing;
        }

        var isCode = value.Length is >= 3 and <= 8 && char.IsAsciiLetter(value[0]) && char.IsAsciiDigit(value[1]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c == '.');
        return (Diagnosis)await Engine.CreateEntityAsync(nameof(Diagnosis),
            Values((nameof(Diagnosis.Description), value), (nameof(Diagnosis.Icd10Code), isCode ? upper : null)), ct: ct);
    }

    internal async Task<(EncounterTransaction Transaction, int TotalCents)> AddChargeAsync(
        Encounter encounter, Provider provider, ChargeSpec fixture, int sequence, CancellationToken ct)
    {
        var code = fixture.Hcpcs.ToUpperInvariant();
        var hcpcs = await Context.DbContext.HcpcsCodes.OrderBy(row => row.Id).FirstOrDefaultAsync(row => row.Code == code, ct) ??
            await new HcpcsCodeBuilder(Context).WithCode(code).WithDescription(code).Build();
        var charge = await Context.DbContext.Charges.OrderBy(row => row.Id).FirstOrDefaultAsync(row => row.HcpcsCodeId == hcpcs.Id, ct) ??
            await new ChargeBuilder(Context).WithHcpcsCode(hcpcs).WithDescription(code).Build();
        var period = await EnsureAccountingPeriodAsync(encounter, provider, ct);

        var quantity = SpecValidator.ChargeQuantity(fixture);
        var cents = checked((int)((fixture.UnitPrice ?? SpecValidator.DefaultChargeUnitPrice) * 100));
        var total = checked((int)decimal.Round(cents * quantity, 0, MidpointRounding.AwayFromZero));
        var status = SpecValidator.ParseEnum<EncounterTransactionStatus>(fixture.Status) ?? EncounterTransactionStatus.Posted;
        var transactionBuilder = new EncounterTransactionBuilder(Context).WithEncounter(encounter).WithSequence(sequence)
            .WithAccountingPeriod(period);
        if (status == EncounterTransactionStatus.Pending)
        {
            transactionBuilder.AsPendingCharge(total).WithPostedAtTimestamp(Now);
        }
        else
        {
            transactionBuilder.AsPostedCharge(total).WithStatus(status).WithPostedAtTimestamp(Now);
        }
        var transaction = await transactionBuilder.Build();
        var attribute = new EncounterTransactionChargeAttributeBuilder(Context).WithTransaction(transaction)
            .WithCharge(charge).WithHcpcs(code).WithQuantity(quantity);
        attribute.BuildWithoutSave().UnitPrice = cents;
        await attribute.Build();
        return (transaction, total);
    }

    internal async Task<int> AddCreditAsync(
        Encounter encounter, Provider provider, Payor payor, CreditSpec fixture,
        EncounterTransaction? chargeTransaction, int runningBalance, int sequence, CancellationToken ct)
    {
        var adjustmentType = SpecValidator.ParseEnum<CreditAdjustmentType>(fixture.Type) ?? CreditAdjustmentType.Payment;
        var credit = await EnsureCreditAsync(adjustmentType, fixture.Description, ct);
        var period = await EnsureAccountingPeriodAsync(encounter, provider, ct);
        var amountCents = checked((int)decimal.Round(fixture.Amount * 100m, 0, MidpointRounding.AwayFromZero));
        var nextBalance = runningBalance - amountCents;
        var status = SpecValidator.ParseEnum<EncounterTransactionStatus>(fixture.Status) ?? EncounterTransactionStatus.Posted;
        var serviceDate = encounter.DateOfServiceDate ?? Now.Date;

        var transaction = await new EncounterTransactionBuilder(Context)
            .WithEncounter(encounter)
            .WithSequence(sequence)
            .WithAccountingPeriod(period)
            .AsPostedCredit(nextBalance)
            .WithStatus(status)
            .WithDescription(credit.GeneralDescription ?? adjustmentType.ToString())
            .WithPostedAtTimestamp(Now)
            .Build();

        var creditGroup = await new EncounterTransactionCreditGroupBuilder(Context)
            .WithPostingType(chargeTransaction is not null
                ? EncounterTransactionCreditGroupPostingType.Line_Item
                : EncounterTransactionCreditGroupPostingType.Bulk)
            .WithChosenPayor(payor)
            .WithChosenCredit(credit)
            .WithEffectiveDate(serviceDate)
            .WithTotalPaidAmount(adjustmentType == CreditAdjustmentType.Payment ? amountCents : 0)
            .Build();

        EncounterTransactionServiceLine? serviceLine = null;
        if (chargeTransaction is not null)
        {
            serviceLine = new EncounterTransactionServiceLine
            {
                EncounterTransactionCreditGroupId = creditGroup.Id,
                EncounterChargeTransactionId = chargeTransaction.Id,
                BilledAmount = chargeTransaction.BalanceAmount ?? 0,
                CreatedAtTimestamp = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified),
                UpdatedAtTimestamp = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified)
            };
            Context.DbContext.GetDbSet<EncounterTransactionServiceLine>().Add(serviceLine);
            await Context.DbContext.SaveChangesAsync(ct);
            Context.Register(serviceLine);
        }

        var attributeBuilder = new EncounterTransactionCreditAttributeBuilder(Context)
            .WithTransaction(transaction)
            .WithCreditGroup(creditGroup)
            .WithCredit(credit)
            .WithPayor(payor)
            .WithAmount(amountCents);
        if (chargeTransaction is not null)
        {
            attributeBuilder.WithChargeTransaction(chargeTransaction);
        }
        var attributeEntity = attributeBuilder.BuildWithoutSave();
        attributeEntity.EncounterTransactionServiceLineId = serviceLine?.Id;
        var creditAttribute = await attributeBuilder.Build();

        foreach (var rawCode in fixture.DenialCodes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var denialCode = await EnsureDenialCodeAsync(rawCode, ct);
            var link = new EncounterTransactionCreditAttributeDenialCode
            {
                EncounterTransactionCreditAttributeId = creditAttribute.Id,
                DenialCodeId = denialCode.Id,
                CreatedAtTimestamp = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified),
                UpdatedAtTimestamp = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified)
            };
            Context.DbContext.GetDbSet<EncounterTransactionCreditAttributeDenialCode>().Add(link);
            await Context.DbContext.SaveChangesAsync(ct);
            Context.Register(link);
        }

        return nextBalance;
    }

    private async Task<AccountingPeriod> EnsureAccountingPeriodAsync(Encounter encounter, Provider provider, CancellationToken ct)
    {
        var serviceDate = encounter.DateOfServiceDate ?? Now.Date;
        return await Context.DbContext.AccountingPeriods.OrderBy(row => row.Id)
            .FirstOrDefaultAsync(row => row.ProviderId == provider.Id && row.IsOpen == true &&
                (row.StartDate == default || (row.StartDate <= serviceDate && row.EndDate >= serviceDate)), ct) ??
            await new AccountingPeriodBuilder(Context).WithProvider(provider).ForDate(serviceDate).Open().Build();
    }

    private async Task<Credit> EnsureCreditAsync(CreditAdjustmentType adjustmentType, string? description, CancellationToken ct)
    {
        var credits = Context.DbContext.Credits.OrderBy(row => row.Id);
        Credit? existing;
        if (description is not null)
        {
            var upper = description.ToUpperInvariant();
            existing = await credits.FirstOrDefaultAsync(
                row => row.IsEnabled == true && row.AdjustmentType == adjustmentType &&
                    row.GeneralDescription != null && row.GeneralDescription.ToUpper() == upper, ct);
        }
        else
        {
            existing = await credits.FirstOrDefaultAsync(
                row => row.IsEnabled == true && row.AdjustmentType == adjustmentType, ct);
        }
        if (existing is not null)
        {
            Context.Register(existing);
            return existing;
        }

        var creditType = await Context.DbContext.CreditTypes.OrderBy(row => row.Id)
            .FirstOrDefaultAsync(row => row.IsEnabled == true, ct) ??
            await new CreditTypeBuilder(Context).WithName("General").Enable().Build();

        var name = description ?? adjustmentType.ToString().Replace('_', ' ');
        if (name.Length > 32)
        {
            name = name[..32];
        }
        return await new CreditBuilder(Context)
            .WithName(name)
            .WithCreditType(creditType)
            .WithAdjustmentType(adjustmentType)
            .Enable()
            .Build();
    }

    private async Task<DenialCode> EnsureDenialCodeAsync(string rawCode, CancellationToken ct)
    {
        var code = rawCode.Trim().ToUpperInvariant();
        var existing = await Context.DbContext.GetDbSet<DenialCode>().OrderBy(row => row.Id)
            .FirstOrDefaultAsync(row => row.Code != null && row.Code.ToUpper() == code, ct);
        if (existing is not null)
        {
            Context.Register(existing);
            return existing;
        }

        var category = await Context.DbContext.GetDbSet<DenialCategory>().OrderBy(row => row.Id)
            .FirstOrDefaultAsync(row => row.IsEnabled == true, ct);
        if (category is null)
        {
            category = new DenialCategory { Name = "Seed Denial Category", IsEnabled = true };
            Context.DbContext.GetDbSet<DenialCategory>().Add(category);
            await Context.DbContext.SaveChangesAsync(ct);
            Context.Register(category);
        }

        var created = new DenialCode
        {
            Code = code,
            Description = $"Seeded denial code {code}",
            DenialCategoryId = category.Id,
            IsEnabled = true,
            IsZeroPaymentTriggered = false
        };
        Context.DbContext.GetDbSet<DenialCode>().Add(created);
        await Context.DbContext.SaveChangesAsync(ct);
        Context.Register(created);
        return created;
    }

    private async Task AddTagAsync(Encounter encounter, string key, string value, CancellationToken ct)
    {
        if (ModelGraphEngine.FindEntityType(Db.Model, "EncounterTag") is not null)
        {
            await Engine.CreateEntityAsync("EncounterTag", Values(("Key", key), ("Value", value)), Link(encounter), ct);
        }
    }

    private static T FindLookup<T>(IEnumerable<T> rows, Func<T, string?> name, string value, string field) where T : class =>
        rows.FirstOrDefault(row => string.Equals(name(row), value, StringComparison.OrdinalIgnoreCase)) ??
        throw new SeedValidationException("resolve_reference", typeof(T).Name, field, $"No reference row is named '{value}'.", "Use a name in the target database.");

    private static Dictionary<string, JsonElement> Values(params (string Name, object? Value)[] values) =>
        values.ToDictionary(pair => pair.Name, pair => JsonSerializer.SerializeToElement(pair.Value));

    private static Dictionary<string, object> Link(object row) => new() { [row.GetType().Name] = row };

    private static ProviderSpec Merge(ProviderSpec? root, ProviderSpec? instance) => new(
        instance?.Name ?? root?.Name, instance?.State ?? root?.State, instance?.Npi ?? root?.Npi,
        instance?.Ein ?? root?.Ein, instance?.Alias ?? root?.Alias);

    private static PayorSpec Merge(PayorSpec? root, PayorSpec? instance) => new(
        instance?.Name ?? (instance?.Alias is null ? root?.Name : null),
        instance?.Alias ?? (instance?.Name is null ? root?.Alias : null),
        instance?.State ?? root?.State);

    private static PatientSpec Merge(PatientSpec? root, PatientSpec? instance) => new(
        instance?.FirstName ?? root?.FirstName, instance?.LastName ?? root?.LastName,
        instance?.DateOfBirth ?? (instance?.Age is null ? root?.DateOfBirth : null),
        instance?.Age ?? root?.Age, instance?.Gender ?? root?.Gender, instance?.State ?? root?.State, instance?.Ssn ?? root?.Ssn);
}
