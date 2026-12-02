using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmart.Seeder.IntegrationTests;

public class EncounterNumberGeneratorTests
{
    [Fact]
    public void Create_UsesYearAndSixDigitSequence()
    {
        var encounterNumber = EncounterNumberGenerator.Create(
            new DateTime(2024, 6, 1),
            "SEED-CP-34567-001");

        Assert.Matches("^24-E[0-9]{6}$", encounterNumber);
    }

    [Fact]
    public void Create_WithSameIdentity_IsDeterministic()
    {
        var dateOfService = new DateTime(2026, 1, 1);

        Assert.Equal(
            EncounterNumberGenerator.Create(dateOfService, "stable-identity"),
            EncounterNumberGenerator.Create(dateOfService, "stable-identity"));
    }

    [Fact]
    public void NormalizeSeedIdentity_PreservesPrefixAndFitsLegacyAccountId()
    {
        var normalized = EncounterNumberGenerator.NormalizeSeedIdentity(
            "SEED-PTC-long-append-run-key-REGULAR-001");

        Assert.StartsWith("SEED-PTC-", normalized);
        Assert.Equal(32, normalized.Length);
    }

    [Theory]
    [InlineData("24-E323423", true)]
    [InlineData("24-E000001", true)]
    [InlineData("E2024323423", false)]
    [InlineData("24-E32342", false)]
    [InlineData("SEED-CP-34567-001", false)]
    public void IsValid_EnforcesCanonicalShape(string encounterNumber, bool expected)
    {
        Assert.Equal(expected, EncounterNumberGenerator.IsValid(encounterNumber));
    }
}