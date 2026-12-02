using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;

/// <summary>
/// Extension methods providing named presets for common encounter scenarios.
/// These presets can be applied to EncounterBuilder to quickly configure encounters
/// for specific clinical scenarios like routine transport, trauma, cardiac emergencies, etc.
/// </summary>
public static class EncounterPresets
{
    #region Clinical Scenario Presets

    /// <summary>
    /// Applies routine BLS transport defaults - non-emergency, basic life support.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Non-Emergency</description></item>
    ///   <item><description>Level of Service: BLS</description></item>
    ///   <item><description>Billed as Emergency: false</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Loaded Mileage: Random 5-25 miles</description></item>
    ///   <item><description>Total Mileage: Random 10-35 miles</description></item>
    ///   <item><description>Date of Service: Recent (within 30 days)</description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var encounter = await new EncounterBuilder(context)
    ///     .ApplyRoutineTransport()
    ///     .WithProvider(provider)
    ///     .WithPatient(patient)
    ///     .Build();
    /// </code>
    /// </example>
    public static async Task<EncounterBuilder> ApplyRoutineTransport(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Non-Emergency",
            r => r.Name == "Non-Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Non-Emergency")
                .WithCategory(ResponseTypeCategory.Non_Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "BLS",
            l => l.Name == "BLS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("BLS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithDateOfService(builder.Context.Faker.Date.Recent(30).SetKindUnspecified())
            .WithLoadedMileage(builder.Context.Faker.Random.Decimal(5, 25))
            .WithIsBilledAsEmergency(false)
            .WithIsMedicallyNecessary(true);
    }

    /// <summary>
    /// Applies trauma scenario defaults - multi-injury with ALS level care.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Emergency</description></item>
    ///   <item><description>Level of Service: ALS</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Loaded Mileage: Random 3-15 miles</description></item>
    ///   <item><description>Date of Service: Recent (within 14 days)</description></item>
    /// </list>
    /// </remarks>
    public static async Task<EncounterBuilder> ApplyTraumaScenario(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Emergency",
            r => r.Name == "Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "ALS",
            l => l.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("ALS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(14).SetKindUnspecified())
            .WithLoadedMileage(builder.Context.Faker.Random.Decimal(3, 15));
    }

    /// <summary>
    /// Applies cardiac emergency defaults - chest pain with ALS protocols.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Emergency</description></item>
    ///   <item><description>Level of Service: ALS</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Date of Service: Recent (within 7 days)</description></item>
    /// </list>
    /// </remarks>
    public static async Task<EncounterBuilder> ApplyCardiacEmergency(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Emergency",
            r => r.Name == "Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "ALS",
            l => l.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("ALS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(7).SetKindUnspecified());
    }

    /// <summary>
    /// Applies interfacility transfer defaults - hospital to hospital, non-emergency.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Non-Emergency</description></item>
    ///   <item><description>Level of Service: BLS</description></item>
    ///   <item><description>Billed as Emergency: false</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Loaded Mileage: Random 15-50 miles (longer distances typical)</description></item>
    ///   <item><description>Date of Service: Recent (within 30 days)</description></item>
    /// </list>
    /// </remarks>
    public static async Task<EncounterBuilder> ApplyInterfacilityTransfer(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Non-Emergency",
            r => r.Name == "Non-Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Non-Emergency")
                .WithCategory(ResponseTypeCategory.Non_Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "BLS",
            l => l.Name == "BLS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("BLS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(false)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(30).SetKindUnspecified())
            .WithLoadedMileage(builder.Context.Faker.Random.Decimal(15, 50));
    }

    /// <summary>
    /// Applies pediatric transport defaults - age-appropriate emergency care.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Emergency</description></item>
    ///   <item><description>Level of Service: ALS</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Date of Service: Recent (within 14 days)</description></item>
    /// </list>
    /// Note: The patient should be configured with ApplyPediatricProfile() for age-appropriate data.
    /// </remarks>
    public static async Task<EncounterBuilder> ApplyPediatricTransport(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Emergency",
            r => r.Name == "Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "ALS",
            l => l.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("ALS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(14).SetKindUnspecified());
    }

    /// <summary>
    /// Applies respiratory emergency defaults - difficulty breathing with ALS care.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Approved</description></item>
    ///   <item><description>Response Type: Emergency</description></item>
    ///   <item><description>Level of Service: ALS</description></item>
    ///   <item><description>Billed as Emergency: true</description></item>
    ///   <item><description>Medically Necessary: true</description></item>
    ///   <item><description>Date of Service: Recent (within 7 days)</description></item>
    /// </list>
    /// </remarks>
    public static async Task<EncounterBuilder> ApplyRespiratoryEmergency(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Emergency",
            r => r.Name == "Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "ALS",
            l => l.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("ALS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(7).SetKindUnspecified());
    }

    /// <summary>
    /// Applies neurological emergency defaults - stroke/seizure with ALS care.
    /// </summary>
    public static async Task<EncounterBuilder> ApplyNeurologicalEmergency(this EncounterBuilder builder)
    {
        var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
            r => r.Name == "Emergency",
            r => r.Name == "Emergency",
            async () => await new ResponseTypeBuilder(builder.Context)
                .WithName("Emergency")
                .WithCategory(ResponseTypeCategory.Emergent)
                .Build());

        var levelOfService = await builder.Context.GetOrCreateSingle<LevelOfService>(
            l => l.Name == "ALS",
            l => l.Name == "ALS",
            async () => await new LevelOfServiceBuilder(builder.Context)
                .WithName("ALS")
                .Enable()
                .Build());

        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithResponseType(responseType)
            .WithLevelOfService(levelOfService)
            .WithIsBilledAsEmergency(true)
            .WithIsMedicallyNecessary(true)
            .WithDateOfService(builder.Context.Faker.Date.Recent(7).SetKindUnspecified());
    }

    #endregion

    #region Status-Based Presets

    /// <summary>
    /// Applies new encounter defaults - encounter just created, not yet processed.
    /// </summary>
    public static EncounterBuilder ApplyNewEncounterDefaults(this EncounterBuilder builder)
    {
        return builder
            .WithStatus(EncounterStatus.New)
            .WithDateOfService(builder.Context.Faker.Date.Recent(3).SetKindUnspecified())
            .WithIsMedicallyNecessary(true);
    }

    /// <summary>
    /// Applies approved encounter defaults - encounter ready for billing.
    /// </summary>
    public static EncounterBuilder ApplyApprovedEncounterDefaults(this EncounterBuilder builder)
    {
        return builder
            .WithStatus(EncounterStatus.Approved)
            .WithDateOfService(builder.Context.Faker.Date.Recent(14).SetKindUnspecified())
            .WithIsMedicallyNecessary(true);
    }

    /// <summary>
    /// Applies pending review defaults - encounter awaiting QA review.
    /// </summary>
    public static EncounterBuilder ApplyPendingReviewDefaults(this EncounterBuilder builder)
    {
        return builder
            .WithStatus(EncounterStatus.Pending)
            .WithDateOfService(builder.Context.Faker.Date.Recent(7).SetKindUnspecified())
            .WithIsMedicallyNecessary(true);
    }

    #endregion
}