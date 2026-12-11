using System.Linq.Expressions;
using EMSmart.Seeder.Model;
using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.Specs;

/// <summary>
/// Idempotently ensures the small, realistic reference data every spec relies on, and
/// registers each row so the EF model engine links new rows to it first.
/// </summary>
public static class BaselineLookups
{
    public static readonly string[] StandardSteps = ["Initial Review", "Coding", "Billing", "Collections"];

    private static readonly (string Code, string Description, ChargeSystemCode SystemCode)[] _charges =
    [
        ("A0425", "Ground Mileage", ChargeSystemCode.Mileage),
        ("A0427", "ALS1 Emergency Base Rate", ChargeSystemCode.Base_Rate),
        ("A0428", "BLS Non-Emergency Base Rate", ChargeSystemCode.Base_Rate),
        ("A0429", "BLS Emergency Base Rate", ChargeSystemCode.Base_Rate),
        ("A0433", "ALS2 Base Rate", ChargeSystemCode.Base_Rate),
        ("A0434", "SCT Base Rate", ChargeSystemCode.Base_Rate)
    ];

    private static readonly (string Code, string Description)[] _diagnoses =
    [
        ("R07.9", "Chest pain, unspecified"),
        ("R06.02", "Shortness of breath"),
        ("S72.001A", "Fracture of unspecified part of neck of right femur, initial encounter"),
        ("I21.9", "Acute myocardial infarction, unspecified"),
        ("R55", "Syncope and collapse"),
        ("R69", "Illness, unspecified")
    ];

    public static async Task EnsureAsync(SeedContext context, CancellationToken ct = default)
    {
        var engine = new ModelGraphEngine(context);
        var db = context.Db;
        var start = DateTime.SpecifyKind(new DateTime(2020, 1, 1), DateTimeKind.Unspecified);
        var end = DateTime.SpecifyKind(new DateTime(2099, 12, 31), DateTimeKind.Unspecified);

        Task<T> Ensure<T>(Expression<Func<T, bool>> match, Func<T> create) where T : class =>
            EnsureAsync(context, engine, match, create, ct);

        await Ensure<ResponseType>(row => row.Name == "Emergency",
            () => new ResponseType { Name = "Emergency", Category = ResponseTypeCategory.Emergent, IsEnabled = true });
        await Ensure<ResponseType>(row => row.Name == "Non-Emergency",
            () => new ResponseType { Name = "Non-Emergency", Category = ResponseTypeCategory.Non_Emergent, IsEnabled = true });
        foreach (var name in new[] { "BLS", "ALS", "ALS2", "SCT" })
        {
            await Ensure<LevelOfService>(row => row.Name == name,
                () => new LevelOfService { Name = name, IsEnabled = true, IsAppliedToAllProviders = true });
        }

        var steps = new Dictionary<string, Step>();
        foreach (var name in StandardSteps)
        {
            steps[name] = await Ensure<Step>(row => row.Name == name, () => new Step { Name = name, IsEnabled = true });
        }
        await EnsureTrackAsync("Standard Track", TrackType.Claim_Submission, StandardSteps);
        await EnsureTrackAsync("Review Pt Billing Track", TrackType.Patient_Invoice, ["Initial Review", "Billing"]);

        var classes = new Dictionary<string, PayorFinancialClass>();
        var types = new Dictionary<string, PayorType>();
        foreach (var (name, code) in new[] { ("Self-Pay", "09"), ("Medicare", "MB"), ("Medicaid", "MC"), ("Commercial", "CI") })
        {
            types[name] = await Ensure<PayorType>(row => row.Name == name,
                () => new PayorType { Name = name, PaymentSourceCode = code, IsEnabled = true });
            classes[name] = await Ensure<PayorFinancialClass>(row => row.Name == name,
                () => new PayorFinancialClass { Name = name, IsEnabled = true });
        }
        foreach (var (name, external, type) in new[]
                 {
                     ("BILL PATIENT", "BILL PATIENT", "Self-Pay"), ("MEDICARE", "Medicare", "Medicare"),
                     ("MEDICAID", "Medicaid", "Medicaid"), ("BLUE CROSS COMMERCIAL", "Blue Cross Commercial", "Commercial")
                 })
        {
            await Ensure<Payor>(row => row.InternalName == name, () => NewPayor(name, external, types[type], classes[type], start, end));
        }

        var mileageType = await Ensure<ChargeType>(row => row.Name == "Mileage", () => new ChargeType { Name = "Mileage", IsEnabled = true });
        var baseType = await Ensure<ChargeType>(row => row.Name == "Base Rate", () => new ChargeType { Name = "Base Rate", IsEnabled = true });
        var category = await Ensure<ChargeCategory>(row => row.Name == "Ambulance Transport",
            () => new ChargeCategory { Name = "Ambulance Transport", IsEnabled = true });
        foreach (var (code, description, systemCode) in _charges)
        {
            var hcpcs = await Ensure<HcpcsCode>(row => row.Code == code, () => new HcpcsCode { Code = code, Description = description });
            await Ensure<Charge>(row => row.HcpcsCodeId == hcpcs.Id, () => new Charge
            {
                HcpcsCodeId = hcpcs.Id,
                ChargeTypeId = (systemCode == ChargeSystemCode.Mileage ? mileageType : baseType).Id,
                ChargeCategoryId = category.Id,
                GeneralDescription = description,
                BillingDescription = description,
                SystemCode = systemCode,
                IsEnabled = true,
                IsAppliedToAllProviders = true,
                IsMileageQuantityAutoUpdated = systemCode == ChargeSystemCode.Mileage
            });
        }
        foreach (var (code, description) in _diagnoses)
        {
            await Ensure<Diagnosis>(row => row.Icd10Code == code, () => new Diagnosis
            {
                Icd10Code = code, Description = description, EffectiveOnDate = start, EffectiveUntilDate = end
            });
        }

        foreach (var (name, modifier) in new[] { ("Residence", "R"), ("Hospital", "H"), ("Nursing Facility", "N") })
        {
            await Ensure<LocationType>(row => row.Name == name, () => new LocationType { Name = name, DefaultModifier = modifier, IsEnabled = true });
        }
        foreach (var (name, type) in new[]
                 {
                     ("General", EncounterNoteCategoryType.Encounter_Note), ("Billing", EncounterNoteCategoryType.Billing_Message),
                     ("Clinical", EncounterNoteCategoryType.EMS_Service_Comment),
                     // E2's Post_Eligibility trigger and Billing Rules eligibility facts match this exact name.
                     ("Eligibility Verification", EncounterNoteCategoryType.Encounter_Note)
                 })
        {
            await Ensure<EncounterNoteCategory>(row => row.Name == name,
                () => new EncounterNoteCategory { Name = name, Type = type, IsEnabled = true, IsAcceptingResponses = true });
        }
        foreach (var (name, format) in new[]
                 {
                     ("837P", SubmissionTypeOutputFormat.EDI_837P), ("837I", SubmissionTypeOutputFormat.EDI_837I),
                     ("Paper", SubmissionTypeOutputFormat.Jasper_Report)
                 })
        {
            await Ensure<SubmissionType>(row => row.Name == name, () => new SubmissionType { Name = name, OutputFormat = format, IsEnabled = true });
        }
        await Ensure<CreditType>(row => row.Name == "General", () => new CreditType { Name = "General", IsEnabled = true });
        await Ensure<DenialCategory>(row => row.Name == "Contractual", () => new DenialCategory { Name = "Contractual", IsEnabled = true });
        await Ensure<ProcessingCenter>(row => row.Name == "Main Processing Center",
            () => new ProcessingCenter { Name = "Main Processing Center", IsEnabled = true });
        await Ensure<EPcrVendor>(row => row.Name == "ESO", () => new EPcrVendor { Name = "ESO", IsEnabled = true });
        await Ensure<TaxonomyCode>(row => row.Code == "341600000X",
            () => new TaxonomyCode { Code = "341600000X", Description = "Ambulance" });
        await Ensure<CollectionAgency>(row => row.Name == "Local Recovery Partners",
            () => new CollectionAgency { Name = "Local Recovery Partners", IsEnabled = true });

        async Task EnsureTrackAsync(string name, TrackType type, string[] stepNames)
        {
            var track = await Ensure<Track>(row => row.Name == name, () => new Track
            {
                Name = name, Type = type, IsEnabled = true, IsAppliedToAllProviders = true
            });
            if (await db.TrackStepConfigurations.AnyAsync(row => row.TrackId == track.Id, ct))
            {
                return;
            }
            for (var i = 0; i < stepNames.Length; i++)
            {
                context.Register(await engine.InsertAsync(new TrackStepConfiguration
                {
                    TrackId = track.Id, StepId = steps[stepNames[i]].Id, Order = (short)(i + 1), AfterNumberOfDays = 0
                }, ct: ct));
            }
        }
    }

    internal static Payor NewPayor(string internalName, string externalName, PayorType type, PayorFinancialClass financialClass,
        DateTime effectiveOn, DateTime effectiveUntil) => new()
    {
        InternalName = internalName,
        ExternalName = externalName,
        PayorTypeId = type.Id,
        PayorFinancialClassId = financialClass.Id,
        EffectiveOnDate = effectiveOn,
        EffectiveUntilDate = effectiveUntil,
        IsEnabled = true,
        IsSelfPay = type.Name == "Self-Pay",
        IsPolicyNumberRequired = type.Name != "Self-Pay",
        IsReleaseSignatureInformationRequired = true,
        IsAssignmentBenefitsSignatureRequired = true,
        IsDefaultAssignmentPaymentAccepted = true,
        IsFractionalMileageAccepted = true,
        PrimaryAddress1 = "PO Box 1000",
        PrimaryCity = "Raleigh",
        PrimaryState = UsStateCode.NC,
        PrimaryZipCode = "27601"
    };

    internal static async Task<T> EnsureAsync<T>(SeedContext context, ModelGraphEngine engine, Expression<Func<T, bool>> match,
        Func<T> create, CancellationToken ct) where T : class
    {
        var row = await context.Db.Set<T>().Where(match).OrderBy(row => EF.Property<int>(row, "Id")).FirstOrDefaultAsync(ct)
            ?? await engine.InsertAsync(create(), ct: ct);
        return context.Register(row);
    }
}
