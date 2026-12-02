using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;

/// <summary>
/// Extension methods providing named presets for common provider profiles.
/// These presets can be applied to ProviderBuilder to quickly configure providers
/// for specific scenarios like 911 EMS, private ambulance, or hospital-based services.
/// </summary>
public static class ProviderPresets
{
    #region Provider Type Presets

    /// <summary>
    /// Applies 911 EMS provider defaults - municipal emergency services.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Active</description></item>
    ///   <item><description>State: Minnesota (MN)</description></item>
    ///   <item><description>Provider Type: Public911</description></item>
    ///   <item><description>Billing Rules: Enabled for all trigger types</description></item>
    ///   <item><description>Eligibility Check: Enabled</description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var provider = await new ProviderBuilder(context)
    ///     .Apply911ProviderDefaults()
    ///     .WithLegalName("Metro City Fire & EMS")
    ///     .Build();
    /// </code>
    /// </example>
    public static ProviderBuilder Apply911ProviderDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled()
            .EnableCacLosNonReview()
            .EnableCacPriorityNonReview()
            .EnableCacMnNonReview();
    }

    /// <summary>
    /// Applies private ambulance provider defaults - non-emergency medical transport.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Active</description></item>
    ///   <item><description>State: Minnesota (MN)</description></item>
    ///   <item><description>Billing Rules: Enabled</description></item>
    ///   <item><description>Focus: Non-emergency transports</description></item>
    /// </list>
    /// </remarks>
    public static ProviderBuilder ApplyPrivateAmbulanceDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled();
    }

    /// <summary>
    /// Applies hospital-based EMS provider defaults.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Active</description></item>
    ///   <item><description>State: Minnesota (MN)</description></item>
    ///   <item><description>Billing Rules: Enabled</description></item>
    ///   <item><description>Focus: Interfacility transfers</description></item>
    /// </list>
    /// </remarks>
    public static ProviderBuilder ApplyHospitalBasedDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled()
            .EnableCacLosNonReview();
    }

    /// <summary>
    /// Applies critical care transport provider defaults.
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Status: Active</description></item>
    ///   <item><description>State: Minnesota (MN)</description></item>
    ///   <item><description>Billing Rules: Enabled</description></item>
    ///   <item><description>All CAC non-review flags: Enabled</description></item>
    /// </list>
    /// </remarks>
    public static ProviderBuilder ApplyCriticalCareDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled()
            .WithCacNonReviewFlags();
    }

    #endregion

    #region State-Based Presets

    /// <summary>
    /// Applies Minnesota provider defaults.
    /// </summary>
    public static ProviderBuilder ApplyMinnesotaDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled()
            .EnableCacMnNonReview();
    }

    /// <summary>
    /// Applies Wisconsin provider defaults.
    /// </summary>
    public static ProviderBuilder ApplyWisconsinDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.WI)
            .WithBillingRulesEnabled();
    }

    /// <summary>
    /// Applies Texas provider defaults.
    /// </summary>
    public static ProviderBuilder ApplyTexasDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.TX)
            .WithBillingRulesEnabled();
    }

    #endregion

    #region Testing Presets

    /// <summary>
    /// Applies minimal provider defaults for quick test setup.
    /// Only sets the essential required fields.
    /// </summary>
    public static ProviderBuilder ApplyMinimalTestDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN);
    }

    /// <summary>
    /// Applies full test provider defaults with all billing rules enabled.
    /// Use this for comprehensive billing rules testing.
    /// </summary>
    public static ProviderBuilder ApplyFullTestDefaults(this ProviderBuilder builder)
    {
        return builder
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN)
            .WithBillingRulesEnabled()
            .WithCacNonReviewFlags();
    }

    /// <summary>
    /// Applies provider defaults optimized for billing rules testing.
    /// Equivalent to ApplyBillingRulesTestDefaults() on the builder.
    /// </summary>
    public static ProviderBuilder ApplyBillingRulesTestProfile(this ProviderBuilder builder)
    {
        return builder.ApplyBillingRulesTestDefaults();
    }

    #endregion
}