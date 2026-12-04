using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ProviderBuilder : EntityBuilderBase<Provider>
{
    public ProviderBuilder(BuilderContext context)
        : base(context) { }

    public override Provider BuildDefault()
    {
        var companyName = Truncate(_faker.Company.CompanyName(), 55);
        var state = _faker.Random.Enum(UsStateCode.None);
        var street = Truncate(_faker.Address.StreetAddress(), 55);
        var city = Truncate(_faker.Address.City(), 30);
        var zip = _faker.Address.ZipCode("#####");
        var county = Truncate(_faker.Address.County(), 128);

        return new Provider
        {
            LegalName = companyName,
            DisplayName = companyName,
            DoingBusinessAsName = Truncate(companyName + " EMS", 60),
            Status = ProviderStatus.Active,
            PhysicalAddress1 = street,
            PhysicalCity = city,
            PhysicalState = state,
            PhysicalZipCode = zip,
            PhysicalCounty = county,
            RemittanceAddress1 = street,
            RemittanceCity = city,
            RemittanceState = state,
            RemittanceZipCode = zip,
            RemittanceCounty = county,
            AccountManager = Truncate(_faker.Name.FullName(), 128),
            BillingMethod = ProviderBillingMethod.Method_II,
            Phone1 = _faker.GeneratePhoneNumber(),
            Email = _faker.Internet.Email(),
            FederalTaxId = _faker.GenerateFederalTaxId(),
            Npi = _faker.GenerateNpi(),
            ContractGoLiveDate = _faker.Date.Past(5).SetKindUnspecified(),
            FirstDateOfService = _faker.Date.Past(10).SetKindUnspecified(),
            LastDateOfService = _faker.Date.Future(10).SetKindUnspecified(),
            FiscalYearStart = _faker.Date.Past(1).SetKindUnspecified(),
            IsInCollections = false,
            IsInDebtSetoff = false,
            IsInWageGarnishment = false,
            IsEligibilityCheckEnabled = true,
            IsVehicleAndLicenseRequired = false,
            IsCacLosNonReview = false,
            IsCacPriorityNonReview = false,
            IsCacMnNonReview = false,
            IsCacCancelNonReview = false,
            ProviderType = _faker.Random.Enum<ProviderType>(),
            IsParticipatingInAi835Processing = false,
            BillingProcessingCenterId = _context.GetRandom<ProcessingCenter>()?.Id,
            AccountsReceivableProcessingCenterId = _context.GetRandom<ProcessingCenter>()?.Id,
            PostingProcessingCenterId = _context.GetRandom<ProcessingCenter>()?.Id,
            MailRoomProcessingCenterId = _context.GetRandom<ProcessingCenter>()?.Id,
            DefaultTaxonomyId = _context.GetRandom<TaxonomyCode>()?.Id,
            EpcrId = _context.GetRandom<EPcrVendor>()?.Id,
            ClearinghouseId = _context.GetRandom<Clearinghouse>()?.Id,
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength].TrimEnd();

    public ProviderBuilder WithLegalName(string legalName)
    {
        LazyInit();
        _entity!.LegalName = legalName;
        return this;
    }

    public ProviderBuilder WithDisplayName(string displayName)
    {
        LazyInit();
        _entity!.DisplayName = displayName;
        return this;
    }

    public ProviderBuilder WithState(UsStateCode state)
    {
        LazyInit();
        _entity!.PhysicalState = state;
        return this;
    }

    public ProviderBuilder WithStatus(ProviderStatus status)
    {
        LazyInit();
        _entity!.Status = status;
        return this;
    }

    /// <summary>
    /// Conditionally set the state if a value is provided
    /// </summary>
    public ProviderBuilder WithStateIfProvided(UsStateCode? state)
    {
        if (state.HasValue)
        {
            WithState(state.Value);
        }
        return this;
    }

    /// <summary>
    /// Sets the ePCR vendor.
    /// </summary>
    public ProviderBuilder WithEpcrVendor(EPcrVendor epcrVendor)
    {
        LazyInit();
        _entity!.EpcrVendor = epcrVendor;
        _entity!.EpcrId = epcrVendor.Id;
        return this;
    }

    /// <summary>
    /// Sets the mail room processing center.
    /// </summary>
    public ProviderBuilder WithMailRoomProcessingCenter(ProcessingCenter processingCenter)
    {
        LazyInit();
        _entity!.MailRoomProcessingCenter = processingCenter;
        _entity!.MailRoomProcessingCenterId = processingCenter.Id;
        return this;
    }

    /// <summary>
    /// Sets the clearinghouse.
    /// </summary>
    public ProviderBuilder WithClearinghouse(Clearinghouse clearinghouse)
    {
        LazyInit();
        _entity!.Clearinghouse = clearinghouse;
        _entity!.ClearinghouseId = clearinghouse.Id;
        return this;
    }

    /// <summary>
    /// Create billing rule configurations for all rule types (Post_Approval, Post_Creation, Post_Eligibility)
    /// Uses EF navigation properties - call BEFORE Build()
    /// </summary>
    public ProviderBuilder WithBillingRulesEnabled()
    {
        LazyInit();

        // Initialize collection if null
        _entity!.BillingRuleConfigurations ??=
            new List<Domain.Entities.ProviderBillingRuleConfiguration>();

        var ruleTypes = new[]
        {
            EncounterBillingRuleType.Post_Approval,
            EncounterBillingRuleType.Post_Creation,
            EncounterBillingRuleType.Post_Eligibility,
            EncounterBillingRuleType.Post_Track_Change,
        };

        foreach (var ruleType in ruleTypes)
        {
            var config = new ProviderBillingRuleConfiguration
            {
                RuleType = ruleType,
                IsEnabled = true,
                CreatedAtTimestamp = DateTime.UtcNow.SetKindUnspecified(),
                UpdatedAtTimestamp = DateTime.UtcNow.SetKindUnspecified(),
                CreatedByUserId = 1, // System user
                CreatedByUserName = "System",
                UpdatedByUserId = 1,
                UpdatedByUserName = "System",
            };

            _entity!.BillingRuleConfigurations.Add(config);
        }

        return this;
    }

    /// <summary>
    /// Create an open accounting period for this provider
    /// Must be called AFTER Build() since it needs the Provider ID
    /// </summary>
    public async Task<ProviderBuilder> WithOpenAccountingPeriod()
    {
        if (_entity == null)
        {
            throw new InvalidOperationException(
                "Cannot add accounting period before building the provider. Call Build() first."
            );
        }

        if (_entity.Id == 0)
        {
            throw new InvalidOperationException(
                "Cannot add accounting period for unsaved provider. Call Build() first."
            );
        }

        var accountingPeriod = new AccountingPeriod
        {
            ProviderId = _entity.Id,
            Name = $"{DateTime.UtcNow:yyyyMM}", // Max 7 chars, e.g. "202510"
            StartDate = DateTime.UtcNow.AddMonths(-1).SetKindUnspecified(),
            EndDate = DateTime.UtcNow.AddMonths(1).SetKindUnspecified(),
            IsOpen = true,
        };

        _context.DbContext.AccountingPeriods.Add(accountingPeriod);
        await _context.DbContext.SaveChangesAsync(_context.CancellationToken);

        // Register in context so other builders can use it
        _context.Register(accountingPeriod);

        return this;
    }

    /// <summary>
    /// Enable all CAC non-review flags (LOS, Priority, MN)
    /// </summary>
    public ProviderBuilder WithCacNonReviewFlags()
    {
        return EnableCacLosNonReview().EnableCacPriorityNonReview().EnableCacMnNonReview();
    }

    /// <summary>
    /// Enables CAC Level of Service non-review flag.
    /// </summary>
    public ProviderBuilder EnableCacLosNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacLosNonReview = true);

    /// <summary>
    /// Disables CAC Level of Service non-review flag.
    /// </summary>
    public ProviderBuilder DisableCacLosNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacLosNonReview = false);

    /// <summary>
    /// Enables CAC Priority non-review flag.
    /// </summary>
    public ProviderBuilder EnableCacPriorityNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacPriorityNonReview = true);

    /// <summary>
    /// Disables CAC Priority non-review flag.
    /// </summary>
    public ProviderBuilder DisableCacPriorityNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacPriorityNonReview = false);

    /// <summary>
    /// Enables CAC MN (Minnesota) non-review flag.
    /// </summary>
    public ProviderBuilder EnableCacMnNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacMnNonReview = true);

    /// <summary>
    /// Disables CAC MN (Minnesota) non-review flag.
    /// </summary>
    public ProviderBuilder DisableCacMnNonReview() =>
        SetFlag<ProviderBuilder>(e => e.IsCacMnNonReview = false);

    /// <summary>
    /// Adds multiple locations with customization.
    /// Creates ProviderLocation join table entries automatically.
    /// </summary>
    /// <param name="configurations">Configuration actions for each location</param>
    /// <example>
    /// <code>
    /// provider.WithLocations(
    ///     l => l.WithName("Main Office").WithLocationType(officeType),
    ///     l => l.WithName("Satellite Clinic").WithLocationType(clinicType)
    /// )
    /// </code>
    /// </example>
    public ProviderBuilder WithLocations(params Action<LocationBuilder>[] configurations)
    {
        LazyInit();
        _entity!.ProviderLocations = InitializeCollection(
            e => e.ProviderLocations,
            (e, col) => e.ProviderLocations = col
        );

        foreach (var configure in configurations)
        {
            var locationBuilder = new LocationBuilder(_context);
            configure(locationBuilder);
            var location = locationBuilder.BuildWithoutSave();

            // Create join table entry
            var providerLocation = new ProviderLocation
            {
                Provider = _entity!,
                Location = location,
            };

            _entity!.ProviderLocations.Add(providerLocation);
        }

        return this;
    }

    /// <summary>
    /// Adds a primary location.
    /// Convenience method for single location case.
    /// </summary>
    /// <param name="configure">Configuration action for the location</param>
    /// <example>
    /// <code>
    /// provider.WithPrimaryLocation(l => l.WithName("Main Office"))
    /// </code>
    /// </example>
    public ProviderBuilder WithPrimaryLocation(Action<LocationBuilder> configure)
    {
        return WithLocations(configure);
    }

    /// <summary>
    /// Adds multiple collection agencies with customization.
    /// Creates CollectionAgencyProvider join table entries automatically.
    /// </summary>
    /// <param name="configurations">Configuration actions for each collection agency</param>
    /// <example>
    /// <code>
    /// provider.WithCollectionAgencies(
    ///     ca => ca.WithName("ABC Collections").Enable(),
    ///     ca => ca.WithName("XYZ Recovery").Enable()
    /// )
    /// </code>
    /// </example>
    public ProviderBuilder WithCollectionAgencies(
        params Action<CollectionAgencyBuilder>[] configurations
    )
    {
        LazyInit();
        _entity!.CollectionAgencyProviders = InitializeCollection(
            e => e.CollectionAgencyProviders,
            (e, col) => e.CollectionAgencyProviders = col
        );

        foreach (var configure in configurations)
        {
            var agencyBuilder = new CollectionAgencyBuilder(_context);
            configure(agencyBuilder);
            var agency = agencyBuilder.BuildWithoutSave();

            // Create join table entry
            var collectionAgencyProvider = new CollectionAgencyProvider
            {
                Provider = _entity!,
                CollectionAgency = agency,
            };

            _entity!.CollectionAgencyProviders.Add(collectionAgencyProvider);
        }

        return this;
    }

    /// <summary>
    /// Adds a single collection agency.
    /// Convenience method for single agency case.
    /// </summary>
    /// <param name="configure">Configuration action for the collection agency</param>
    /// <example>
    /// <code>
    /// provider.WithCollectionAgency(ca => ca.WithName("ABC Collections").Enable())
    /// </code>
    /// </example>
    public ProviderBuilder WithCollectionAgency(Action<CollectionAgencyBuilder> configure)
    {
        return WithCollectionAgencies(configure);
    }

    #region Named Configuration Presets

    public ProviderBuilder ApplyBillingRulesTestDefaults()
    {
        return WithBillingRulesEnabled()
            .EnableCacLosNonReview()
            .EnableCacPriorityNonReview()
            .EnableCacMnNonReview()
            .WithStatus(ProviderStatus.Active)
            .WithState(UsStateCode.MN);
    }

    #endregion
}