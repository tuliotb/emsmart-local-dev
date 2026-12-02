using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;

/// <summary>
/// Extension methods providing named presets for common patient profiles.
/// These presets can be applied to PatientBuilder to quickly configure patients
/// for specific demographics like geriatric, pediatric, or multi-coverage scenarios.
/// </summary>
public static class PatientPresets
{
    private static readonly UsStateCode[] WeightedResidenceStates =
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

    public static PatientBuilder ApplyGeographicDistribution(this PatientBuilder builder)
    {
        return builder.WithResidenceState(PickDistributedState(builder));
    }

    private static UsStateCode PickDistributedState(PatientBuilder builder)
    {
        return WeightedResidenceStates[builder.Context.Random.Next(WeightedResidenceStates.Length)];
    }

    #region Age-Based Presets

    /// <summary>
    /// Applies geriatric patient profile (65+) - typical Medicare patient.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Age: Random between 65-90 years</description></item>
    ///   <item><description>Gender: Random</description></item>
    ///   <item><description>Residence State: Minnesota (MN)</description></item>
    /// </list>
    /// Note: Coverage should be added separately using WithMedicareCoverage() or similar.
    /// </remarks>
    public static PatientBuilder ApplyGeriatricProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var age = builder.Context.Faker.Random.Int(
            FakerConstants.ElderlyMinAge,
            FakerConstants.ElderlyMaxAge);

        return builder
            .WithAge(age)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    /// <summary>
    /// Applies young adult patient profile (18-40) - typical commercial insurance patient.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Age: Random between 18-40 years</description></item>
    ///   <item><description>Gender: Random</description></item>
    ///   <item><description>Residence State: Minnesota (MN)</description></item>
    /// </list>
    /// </remarks>
    public static PatientBuilder ApplyYoungAdultProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var age = builder.Context.Faker.Random.Int(18, 40);

        return builder
            .WithAge(age)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    /// <summary>
    /// Applies middle-aged adult patient profile (41-64).
    /// </summary>
    public static PatientBuilder ApplyMiddleAgedProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var age = builder.Context.Faker.Random.Int(41, 64);

        return builder
            .WithAge(age)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    /// <summary>
    /// Applies pediatric patient profile (1-17) - child or adolescent.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Age: Random between 1-17 years</description></item>
    ///   <item><description>Gender: Random</description></item>
    ///   <item><description>Residence State: Minnesota (MN)</description></item>
    /// </list>
    /// Note: Guardian information should be added separately as needed.
    /// </remarks>
    public static PatientBuilder ApplyPediatricProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var age = builder.Context.Faker.Random.Int(
            Math.Max(1, FakerConstants.PediatricMinAge),
            FakerConstants.PediatricMaxAge);

        return builder
            .WithAge(age)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    /// <summary>
    /// Applies infant patient profile (0-1 years).
    /// </summary>
    public static PatientBuilder ApplyInfantProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        return builder
            .WithAge(0)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    /// <summary>
    /// Applies random adult profile (18-90 years).
    /// </summary>
    public static PatientBuilder ApplyRandomAdultProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var age = builder.Context.Faker.Random.Int(
            FakerConstants.AdultMinAge,
            FakerConstants.ElderlyMaxAge);

        return builder
            .WithAge(age)
            .WithResidenceState(state ?? UsStateCode.MN);
    }

    #endregion

    #region Coverage-Based Presets

    /// <summary>
    /// Applies Medicare coverage to the patient (primary coverage).
    /// </summary>
    /// <remarks>
    /// Creates or retrieves a Medicare payor and adds it as primary coverage.
    /// Best used with ApplyGeriatricProfile() for realistic patient data.
    /// </remarks>
    public static async Task<PatientBuilder> WithMedicareCoverage(this PatientBuilder builder)
    {
        var medicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context);

        return builder.WithPrimaryCoverage(c => c.WithPayor(medicare));
    }

    /// <summary>
    /// Applies Medicaid coverage to the patient (primary coverage).
    /// </summary>
    public static async Task<PatientBuilder> WithMedicaidCoverage(this PatientBuilder builder)
    {
        var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context);

        return builder.WithPrimaryCoverage(c => c.WithPayor(medicaid));
    }

    /// <summary>
    /// Applies self-pay (Bill Patient) coverage to the patient.
    /// </summary>
    public static async Task<PatientBuilder> WithSelfPayCoverage(this PatientBuilder builder)
    {
        var selfPay = await BasicDataHelper.GetOrCreateSelfPayPayor(builder.Context);

        return builder.WithPrimaryCoverage(c => c.WithPayor(selfPay));
    }

    /// <summary>
    /// Applies dual coverage (Medicare + Medicaid) to the patient.
    /// Common for low-income elderly patients.
    /// </summary>
    public static async Task<PatientBuilder> WithDualCoverage(this PatientBuilder builder)
    {
        var medicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context);
        var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context);

        return builder
            .WithPrimaryCoverage(c => c.WithPayor(medicare))
            .WithSecondaryCoverage(c => c.WithPayor(medicaid));
    }

    public static async Task<PatientBuilder> ApplyCoverageForAge(this PatientBuilder builder, int age, UsStateCode? state = null)
    {
        if (age >= FakerConstants.ElderlyMinAge)
        {
            if (builder.Context.Random.Next(100) < 20)
            {
                var medicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context, state);
                var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context, state);
                return builder
                    .WithPrimaryCoverage(c => c.WithPayor(medicare))
                    .WithSecondaryCoverage(c => c.WithPayor(medicaid));
            }

            var elderlyMedicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context, state);
            return builder.WithPrimaryCoverage(c => c.WithPayor(elderlyMedicare));
        }

        if (age < FakerConstants.AdultMinAge)
        {
            var pediatricRoll = builder.Context.Random.Next(100);
            if (pediatricRoll < 55)
            {
                var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context, state);
                return builder.WithPrimaryCoverage(c => c.WithPayor(medicaid));
            }

            if (pediatricRoll < 95)
            {
                var commercial = await BasicDataHelper.GetOrCreateCommercialPayor(builder.Context);
                return builder.WithPrimaryCoverage(c => c.WithPayor(commercial));
            }

            var selfPay = await BasicDataHelper.GetOrCreateSelfPayPayor(builder.Context);
            return builder.WithPrimaryCoverage(c => c.WithPayor(selfPay));
        }

        var adultRoll = builder.Context.Random.Next(100);
        if (adultRoll < 50)
        {
            var commercial = await BasicDataHelper.GetOrCreateCommercialPayor(builder.Context);
            return builder.WithPrimaryCoverage(c => c.WithPayor(commercial));
        }

        if (adultRoll < 75)
        {
            var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context, state);
            return builder.WithPrimaryCoverage(c => c.WithPayor(medicaid));
        }

        if (adultRoll < 90)
        {
            var selfPay = await BasicDataHelper.GetOrCreateSelfPayPayor(builder.Context);
            return builder.WithPrimaryCoverage(c => c.WithPayor(selfPay));
        }

        var disabilityMedicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context, state);
        return builder.WithPrimaryCoverage(c => c.WithPayor(disabilityMedicare));
    }

    public static async Task<PatientBuilder> ApplyRealisticPatientProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var selectedState = state ?? PickDistributedState(builder);
        var roll = builder.Context.Random.Next(100);
        int age;

        if (roll < 5)
        {
            age = 0;
        }
        else if (roll < 20)
        {
            age = builder.Context.Faker.Random.Int(1, FakerConstants.PediatricMaxAge);
        }
        else if (roll < 80)
        {
            age = builder.Context.Faker.Random.Int(FakerConstants.AdultMinAge, FakerConstants.AdultMaxAge);
        }
        else
        {
            age = builder.Context.Faker.Random.Int(FakerConstants.ElderlyMinAge, FakerConstants.ElderlyMaxAge);
        }

        builder.WithAge(age).WithResidenceState(selectedState);
        return await builder.ApplyCoverageForAge(age, selectedState);
    }

    #endregion

    #region Combined Presets (Age + Coverage)

    /// <summary>
    /// Applies complete geriatric Medicare patient profile.
    /// Combines geriatric age profile with Medicare coverage.
    /// </summary>
    /// <example>
    /// <code>
    /// var patient = await new PatientBuilder(context)
    ///     .ApplyGeriatricMedicareProfile()
    ///     .Build();
    /// </code>
    /// </example>
    public static async Task<PatientBuilder> ApplyGeriatricMedicareProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var selectedState = state ?? UsStateCode.MN;
        var medicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context, selectedState);
        return builder
            .ApplyGeriatricProfile(selectedState)
            .WithPrimaryCoverage(c => c.WithPayor(medicare));
    }

    /// <summary>
    /// Applies complete dual-eligible elderly patient profile.
    /// Combines geriatric age profile with Medicare + Medicaid coverage.
    /// </summary>
    public static async Task<PatientBuilder> ApplyDualEligibleProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var selectedState = state ?? UsStateCode.MN;
        var medicare = await BasicDataHelper.GetOrCreateMedicarePayor(builder.Context, selectedState);
        var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context, selectedState);
        return builder
            .ApplyGeriatricProfile(selectedState)
            .WithPrimaryCoverage(c => c.WithPayor(medicare))
            .WithSecondaryCoverage(c => c.WithPayor(medicaid));
    }

    /// <summary>
    /// Applies complete pediatric Medicaid patient profile.
    /// Combines pediatric age profile with Medicaid coverage.
    /// </summary>
    public static async Task<PatientBuilder> ApplyPediatricMedicaidProfile(this PatientBuilder builder, UsStateCode? state = null)
    {
        var selectedState = state ?? UsStateCode.MN;
        var medicaid = await BasicDataHelper.GetOrCreateMedicaidPayor(builder.Context, selectedState);
        return builder
            .ApplyPediatricProfile(selectedState)
            .WithPrimaryCoverage(c => c.WithPayor(medicaid));
    }

    /// <summary>
    /// Applies uninsured adult patient profile.
    /// Combines random adult age profile with self-pay coverage.
    /// </summary>
    public static async Task<PatientBuilder> ApplyUninsuredProfile(this PatientBuilder builder)
    {
        var age = builder.Context.Faker.Random.Int(18, 64);
        var selfPay = await BasicDataHelper.GetOrCreateSelfPayPayor(builder.Context);

        return builder
            .WithAge(age)
            .WithResidenceState(UsStateCode.MN)
            .WithPrimaryCoverage(c => c.WithPayor(selfPay));
    }

    #endregion
}