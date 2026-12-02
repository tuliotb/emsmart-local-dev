using Bogus;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Centralized constants for Bogus Faker data generation.
/// Eliminates magic numbers and provides consistent data patterns across all builders.
/// </summary>
public static class FakerConstants
{
    /// <summary>
    /// Shared Faker instance for use in presets and extension methods.
    /// </summary>
    public static readonly Faker Faker = new();

    // Encounter ranges
    public const int MinEncounterSequence = 1;
    public const int MaxEncounterSequence = 100000;
    public const decimal MinMileage = 1m;
    public const decimal MaxMileage = 150m;
    public const decimal MinLoadedMileage = 1m;
    public const decimal MaxLoadedMileage = 100m;

    // Phone number format
    public const string PhoneFormat = "(###) ###-####";

    // US identification formats
    public const string NpiFormat = "##########";
    public const string FederalTaxIdFormat = "##-#######";
    public const string SsnFormat = "###-##-####";
    public const string ZipCodeFormat = "#####";

    // Age ranges
    public const int MinAge = 0;
    public const int MaxAge = 100;
    public const int ElderlyMinAge = 65;
    public const int ElderlyMaxAge = 90;
    public const int PediatricMinAge = 0;
    public const int PediatricMaxAge = 17;
    public const int AdultMinAge = 18;
    public const int AdultMaxAge = 64;

    // Date ranges
    public const int PastYearsRange = 10;
    public const int FutureYearsRange = 10;
    public const int RecentDaysRange = 90;

    // String lengths (common)
    public const int ShortStringLength = 50;
    public const int MediumStringLength = 128;
    public const int LongStringLength = 255;
    public const int AlphanumericSuffixLength = 6;

    // Unique name suffixes
    public const int MinUniqueNumberSuffix = 100;
    public const int MaxUniqueNumberSuffix = 999;

    // Date ranges for effective dates
    public const int PastYearsForDates = 5;
    public const int FutureYearsForDates = 10;

    // Common ICD-10 codes
    public static readonly string[] CommonIcd10Codes = { "R07.9", "I10", "E11.9", "J18.9", "M54.50" };

    // ICD-10 codes by clinical scenario
    public static readonly string[] CardiacIcd10Codes = { "R07.9", "I10", "I21.09", "I21.11", "I25.10", "I48.91", "I50.9" };
    public static readonly string[] TraumaIcd10Codes = { "S06.9", "S72.9", "S42.9", "S82.9", "S52.9", "S02.9", "S22.9" };
    public static readonly string[] PediatricIcd10Codes = { "J18.9", "R50.9", "J06.9", "R56.00", "K52.9", "J21.9" };
    public static readonly string[] RespiratoryIcd10Codes = { "J44.1", "J45.901", "J18.9", "J96.00", "R06.00" };
    public static readonly string[] NeurologicalIcd10Codes = { "I63.9", "G40.909", "R55", "G45.9", "R40.20" };

    // Treatment descriptions by scenario
    public static readonly string[] CardiacTreatments =
    {
        "12-lead ECG obtained",
        "IV access established",
        "Aspirin 324mg administered",
        "Nitroglycerin SL administered",
        "Continuous cardiac monitoring",
        "Oxygen therapy via NRB at 15L/min"
    };

    public static readonly string[] TraumaTreatments =
    {
        "Airway management performed",
        "IV access x2 established",
        "Hemorrhage control applied",
        "Spinal immobilization completed",
        "Wound dressing applied",
        "Splinting performed",
        "Cervical collar applied"
    };

    public static readonly string[] PediatricTreatments =
    {
        "Vital signs obtained",
        "Oxygen therapy administered",
        "Parent/guardian present",
        "Weight-based medication calculated",
        "Broselow tape used for sizing"
    };

    public static readonly string[] RoutineTreatments =
    {
        "Vital signs obtained",
        "Patient assessment completed",
        "Transported without incident",
        "Patient monitored throughout transport",
        "Handoff to receiving facility completed"
    };

    public static readonly string[] RespiratoryTreatments =
    {
        "Oxygen therapy initiated",
        "Nebulizer treatment administered",
        "SpO2 monitoring continuous",
        "CPAP/BiPAP applied",
        "Suction performed"
    };

    // Crew credentials
    public static readonly string[] CrewCredentials = { "EMT-B", "EMT-I", "EMT-P", "AEMT", "Paramedic", "Nurse" };

    // Location types
    public static readonly string[] LocationTypes =
    {
        "Hospital", "Clinic", "Nursing Home", "Private Residence",
        "Scene", "Emergency Room", "Urgent Care", "Rehab Center"
    };

    // ePCR vendors
    public static readonly string[] EPcrVendors =
    {
        "ImageTrend", "ESO", "ZOLL", "Medusa", "Custom",
        "HealthEMS", "FirstWatch", "Traumasoft"
    };

    // Character sets
    public const string UppercaseLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    // HCPCS code prefixes (valid single letters)
    public static readonly string[] HcpcsCodePrefixes =
    {
        "A", "B", "C", "D", "E", "G", "J", "K", "L", "M", "P", "Q", "R", "S", "T", "V"
    };

    // Default HCPCS code (common ambulance code)
    public const string DefaultHcpcsCode = "A0426";

    // User sources for transactions
    public static readonly string[] UserSources =
    {
        "System", "Manual", "Import", "API", "BatchProcess"
    };

    // Charge/transaction ranges
    public const decimal MinQuantity = 1m;
    public const decimal MaxQuantity = 10m;
    public const int MinUnitPrice = 10;
    public const int MaxUnitPrice = 5000;
    public const int MinTransactionAmountCents = 1000;
    public const int MaxTransactionAmountCents = 100000;

    // Payor types
    public static readonly string[] PayorTypes =
    {
        "Commercial", "Medicare", "Medicaid", "Self Pay", "Workers Comp",
        "HMO", "PPO", "Tricare", "VA", "Other"
    };

    // Financial classes
    public static readonly string[] FinancialClasses =
    {
        "Primary", "Secondary", "Tertiary", "Quaternary",
        "Other", "Liability", "Auto", "Property"
    };

    // Charge categories
    public static readonly string[] ChargeCategories =
    {
        "Transport", "Supplies", "Medications", "Equipment",
        "Other", "Services", "Procedures", "Labs", "Imaging"
    };

    // Payment source code settings
    public const int PaymentSourceCodeLength = 4;
    public const string AlphanumericCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    // Integration ID ranges
    public const int MinIntegrationId = 1000;
    public const int MaxIntegrationId = 9999;
}

/// <summary>
/// Extension methods for Bogus Faker to generate common data patterns.
/// </summary>
public static class FakerExtensions
{
    /// <summary>
    /// Generates a realistic US phone number in format: (2XX) 2XX-XXXX
    /// Matches database constraint: First digit of area code and exchange must be 2-9 (no 0 or 1)
    /// Database regex: ^\([2-9]{1}\d{2}\) [2-9]{1}\d{2}-\d{4}$
    /// </summary>
    public static string GeneratePhoneNumber(this Faker faker)
    {
        // Area code: first digit 2-9, next 2 digits 0-9
        var areaCode1 = faker.Random.Number(2, 9);
        var areaCode2 = faker.Random.Number(0, 9);
        var areaCode3 = faker.Random.Number(0, 9);

        // Exchange: first digit 2-9, next 2 digits 0-9
        var exchange1 = faker.Random.Number(2, 9);
        var exchange2 = faker.Random.Number(0, 9);
        var exchange3 = faker.Random.Number(0, 9);

        // Line number: 4 digits 0-9
        var line = faker.Random.Number(0, 9999).ToString("D4");

        return $"({areaCode1}{areaCode2}{areaCode3}) {exchange1}{exchange2}{exchange3}-{line}";
    }

    /// <summary>
    /// Generates a 10-digit NPI (National Provider Identifier)
    /// </summary>
    public static string GenerateNpi(this Faker faker)
    {
        return faker.Random.Replace(FakerConstants.NpiFormat);
    }

    /// <summary>
    /// Generates a Federal Tax ID in format: ##-#######
    /// </summary>
    public static string GenerateFederalTaxId(this Faker faker)
    {
        return faker.Random.Replace(FakerConstants.FederalTaxIdFormat);
    }

    /// <summary>
    /// Generates a Social Security Number in format: ###-##-####
    /// </summary>
    public static string GenerateSsn(this Faker faker)
    {
        return faker.Random.Replace(FakerConstants.SsnFormat);
    }

    /// <summary>
    /// Generates a 5-digit US ZIP code
    /// </summary>
    public static string GenerateZipCode(this Faker faker)
    {
        return faker.Random.Replace(FakerConstants.ZipCodeFormat);
    }

    /// <summary>
    /// Generates a HCPCS code in format: Letter + 4 digits (e.g., A0426)
    /// Uses valid HCPCS prefixes
    /// </summary>
    public static string GenerateHcpcsCode(this Faker faker)
    {
        var prefix = faker.PickRandom(FakerConstants.HcpcsCodePrefixes);
        return prefix + faker.Random.Replace("####");
    }

    /// <summary>
    /// Generates a Taxonomy Code in format: 10 digits + X (e.g., 1234567890X)
    /// </summary>
    public static string GenerateTaxonomyCode(this Faker faker)
    {
        return faker.Random.Replace("##########X");
    }
}