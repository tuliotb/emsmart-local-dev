using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PatientBuilder : EntityBuilderBase<Patient>
{
    public PatientBuilder(BuilderContext context) : base(context)
    {
    }

    public override Patient BuildDefault()
    {
        var gender = _faker.PickRandom(new[]
        {
            Gender.Male,
            Gender.Female,
            Gender.Male,
            Gender.Female,
            Gender.Other
        });
        var firstName = gender switch
        {
            Gender.Male => _faker.Name.FirstName(Bogus.DataSets.Name.Gender.Male),
            Gender.Female => _faker.Name.FirstName(Bogus.DataSets.Name.Gender.Female),
            _ => _faker.Name.FirstName()
        };
        var lastName = _faker.Name.LastName();
        var residence = PatientResidenceProfile.Pick(_faker);
        var residenceAddress = BuildAddress1(residence);
        var residencePhone = BuildPhoneNumber(residence.AreaCode);
        var email = BuildSafeEmail(firstName, lastName);
        var age = _faker.Random.Int(FakerConstants.AdultMinAge, FakerConstants.ElderlyMaxAge);

        return new Patient
        {
            FirstName = firstName,
            LastName = lastName,
            MiddleName = _faker.Name.FirstName().Substring(0, 1),
            Gender = gender,
            BirthDate = DateTime.Today.AddYears(-age).AddDays(-_faker.Random.Int(0, 364)).SetKindUnspecified(),
            SSN = GenerateInvalidButPlausibleSsn(),
            ResidenceAddress1 = residenceAddress,
            ResidenceCity = residence.City,
            ResidenceState = residence.State,
            ResidenceZipCode = residence.ZipCode,
            ResidenceCounty = residence.County,
            ResidencePhoneNumberType = _faker.PickRandom(PhoneNumberType.Mobile, PhoneNumberType.Home),
            ResidencePhoneNumber = residencePhone,
            Email = email,
            IsImporting = false,
            IsMailingAddressUsed = false,
            UpdatedAtTimestamp = DateTime.UtcNow.SetKindUnspecified(),
            ResidenceFacilityLocationId = _context.GetRandom<Location>()?.Id
        };
    }

    public PatientBuilder WithFirstName(string firstName)
    {
        LazyInit();
        _entity!.FirstName = firstName;
        return this;
    }

    public PatientBuilder WithLastName(string lastName)
    {
        LazyInit();
        _entity!.LastName = lastName;
        return this;
    }

    public PatientBuilder WithAge(int age)
    {
        LazyInit();
        _entity!.BirthDate = DateTime.Now.AddYears(-age).SetKindUnspecified();
        return this;
    }

    public PatientBuilder WithBirthDate(DateTime birthDate)
    {
        LazyInit();
        _entity!.BirthDate = birthDate.SetKindUnspecified();
        return this;
    }

    public PatientBuilder WithResidenceState(UsStateCode state)
    {
        LazyInit();
        ApplyResidenceProfile(PatientResidenceProfile.ForState(state, _faker));
        return this;
    }

    private void ApplyResidenceProfile(PatientResidenceProfile residence)
    {
        _entity!.ResidenceAddress1 = BuildAddress1(residence);
        _entity!.ResidenceCity = residence.City;
        _entity!.ResidenceState = residence.State;
        _entity!.ResidenceZipCode = residence.ZipCode;
        _entity!.ResidenceCounty = residence.County;
        _entity!.ResidencePhoneNumber = BuildPhoneNumber(residence.AreaCode);
        _entity!.ResidencePhoneNumberType ??= PhoneNumberType.Mobile;
    }

    private string BuildAddress1(PatientResidenceProfile residence)
    {
        return $"{_faker.Random.Int(100, 9999)} {residence.StreetName}";
    }

    private string BuildPhoneNumber(string areaCode)
    {
        var exchange = _faker.Random.Int(200, 999);
        var line = _faker.Random.Int(0, 9999);
        return $"({areaCode}) {exchange:D3}-{line:D4}";
    }

    private string BuildSafeEmail(string firstName, string lastName)
    {
        var normalizedFirst = NormalizeEmailPart(firstName);
        var normalizedLast = NormalizeEmailPart(lastName);
        var suffix = _faker.Random.Int(10, 999);
        return $"{normalizedFirst}.{normalizedLast}{suffix}@example.test";
    }

    private static string NormalizeEmailPart(string value)
    {
        var chars = value
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray();
        return chars.Length == 0 ? "patient" : new string(chars);
    }

    private string GenerateInvalidButPlausibleSsn()
    {
        // 900-999 area numbers are not assigned for SSNs, making this clearly fake while preserving format.
        return $"9{_faker.Random.Int(0, 99):D2}-{_faker.Random.Int(1, 99):D2}-{_faker.Random.Int(1, 9999):D4}";
    }

    private sealed record PatientResidenceProfile(
        UsStateCode State,
        string City,
        string County,
        string ZipCode,
        string AreaCode,
        string StreetName)
    {
        private static readonly PatientResidenceProfile[] Profiles =
        {
            new(UsStateCode.MN, "Minneapolis", "Hennepin", "55415", "612", "Portland Avenue"),
            new(UsStateCode.NC, "Raleigh", "Wake", "27601", "919", "Hargett Street"),
            new(UsStateCode.TX, "Austin", "Travis", "78701", "512", "Congress Avenue"),
            new(UsStateCode.FL, "Tampa", "Hillsborough", "33602", "813", "Ashley Drive"),
            new(UsStateCode.GA, "Atlanta", "Fulton", "30303", "404", "Peachtree Street"),
            new(UsStateCode.IL, "Chicago", "Cook", "60601", "312", "Wacker Drive"),
            new(UsStateCode.CA, "Sacramento", "Sacramento", "95814", "916", "Capitol Mall"),
            new(UsStateCode.NY, "Albany", "Albany", "12207", "518", "State Street"),
            new(UsStateCode.OH, "Columbus", "Franklin", "43215", "614", "High Street"),
            new(UsStateCode.AZ, "Phoenix", "Maricopa", "85004", "602", "Central Avenue")
        };

        public static PatientResidenceProfile Pick(Bogus.Faker faker)
        {
            return Profiles[faker.Random.Int(0, Profiles.Length - 1)];
        }

        public static PatientResidenceProfile ForState(UsStateCode state, Bogus.Faker faker)
        {
            var matches = Profiles.Where(profile => profile.State == state).ToArray();
            return matches.Length == 0
                ? new PatientResidenceProfile(state, "Local City", $"{state} County", "00000", "555", "Main Street")
                : matches[faker.Random.Int(0, matches.Length - 1)];
        }
    }

    /// <summary>
    /// Create patient coverages for this patient with default settings.
    /// Uses EF navigation properties - call BEFORE Build()
    /// Automatically assigns random payors from context.
    /// </summary>
    public PatientBuilder WithCoverages(int count)
    {
        LazyInit();
        _entity!.PatientCoverages = InitializeCollection(
            e => e.PatientCoverages,
            (e, col) => e.PatientCoverages = col
        );

        for (int i = 0; i < count; i++)
        {
            // Get a random payor from context - required for FK constraint
            var payor = _context.GetRandom<Payor>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Payor>());

            var coverage = new PatientCoverageBuilder(_context)
                .WithPatient(_entity!)
                .WithPayor(payor)
                .WithOrder(i + 1)
                .BuildWithoutSave();

            _entity!.PatientCoverages.Add(coverage);
        }

        return this;
    }

    /// <summary>
    /// Adds multiple patient coverages with customization.
    /// Automatically sequences Order starting from 1.
    /// </summary>
    /// <param name="configurations">Configuration actions for each coverage</param>
    /// <example>
    /// <code>
    /// patient.WithCoverages(
    ///     c => c.WithPayor(medicare),
    ///     c => c.WithPayor(secondary)
    /// )
    /// </code>
    /// </example>
    public PatientBuilder WithCoverages(params Action<PatientCoverageBuilder>[] configurations)
    {
        LazyInit();
        _entity!.PatientCoverages = InitializeCollection(
            e => e.PatientCoverages,
            (e, col) => e.PatientCoverages = col
        );

        for (int i = 0; i < configurations.Length; i++)
        {
            var builder = new PatientCoverageBuilder(_context)
                .WithPatient(_entity!)
                .WithOrder(i + 1);
            configurations[i](builder);
            _entity!.PatientCoverages.Add(builder.BuildWithoutSave());
        }

        return this;
    }

    /// <summary>
    /// Adds a primary coverage (Order = 1).
    /// Convenience method for the most common case.
    /// </summary>
    /// <param name="configure">Configuration action for the primary coverage</param>
    /// <example>
    /// <code>
    /// patient.WithPrimaryCoverage(c => c.WithPayor(medicare))
    /// </code>
    /// </example>
    public PatientBuilder WithPrimaryCoverage(Action<PatientCoverageBuilder> configure)
    {
        LazyInit();
        _entity!.PatientCoverages = InitializeCollection(
            e => e.PatientCoverages,
            (e, col) => e.PatientCoverages = col
        );

        var builder = new PatientCoverageBuilder(_context)
            .WithPatient(_entity!)
            .WithOrder(1);
        configure(builder);
        _entity!.PatientCoverages.Add(builder.BuildWithoutSave());

        return this;
    }

    /// <summary>
    /// Adds a secondary coverage (Order = 2).
    /// Convenience method for the common two-coverage case.
    /// </summary>
    /// <param name="configure">Configuration action for the secondary coverage</param>
    /// <example>
    /// <code>
    /// patient.WithSecondaryCoverage(c => c.WithPayor(secondary))
    /// </code>
    /// </example>
    public PatientBuilder WithSecondaryCoverage(Action<PatientCoverageBuilder> configure)
    {
        LazyInit();
        _entity!.PatientCoverages = InitializeCollection(
            e => e.PatientCoverages,
            (e, col) => e.PatientCoverages = col
        );

        var builder = new PatientCoverageBuilder(_context)
            .WithPatient(_entity!)
            .WithOrder(2);
        configure(builder);
        _entity!.PatientCoverages.Add(builder.BuildWithoutSave());

        return this;
    }

    #region Named Configuration Presets

    /// <summary>
    /// Applies elderly patient defaults (65+ years, Medicare coverage).
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Age: Random between 65-90 years</description></item>
    ///   <item><description>Primary Coverage: Medicare (creates/uses from context)</description></item>
    ///   <item><description>Gender: Random</description></item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var patient = await new PatientBuilder(context)
    ///     .ApplyElderlyPatientDefaults()
    ///     .WithFirstName("John")
    ///     .Build();
    /// </code>
    /// </example>
    public PatientBuilder ApplyElderlyPatientDefaults()
    {
        LazyInit();

        var age = _faker.Random.Number(FakerConstants.ElderlyMinAge, FakerConstants.ElderlyMaxAge);
        var medicarePayor = _context.GetRandomFiltered<Payor>(p => p.InternalName == "MEDICARE");

        var builder = this.WithAge(age);

        if (medicarePayor != null)
        {
            builder = builder.WithPrimaryCoverage(c => c.WithPayor(medicarePayor));
        }

        return builder;
    }

    /// <summary>
    /// Applies pediatric patient defaults (0-17 years, guardian required).
    /// </summary>
    /// <remarks>
    /// Configures:
    /// <list type="bullet">
    ///   <item><description>Age: Random between 0-17 years</description></item>
    ///   <item><description>Gender: Random</description></item>
    /// </list>
    /// <para>
    /// Note: Guardian/responsible party should be added separately based on scenario needs.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var patient = await new PatientBuilder(context)
    ///     .ApplyPediatricDefaults()
    ///     .WithFirstName("Emily")
    ///     .Build();
    /// </code>
    /// </example>
    public PatientBuilder ApplyPediatricDefaults()
    {
        var age = _faker.Random.Number(FakerConstants.PediatricMinAge, FakerConstants.PediatricMaxAge);

        return this.WithAge(age);
    }

    #endregion
}