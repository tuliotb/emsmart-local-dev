using System.Text.Json;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Specs;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SpecValidatorTests
{
    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"BadDebtBalance":12.50}""", "12.50")]
    public void BadDebtBalanceIsOptionalFixtureMetadata(string properties, string? expected)
    {
        var encounter = new EncounterSpec
        {
            Properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(properties)
        };

        Assert.Equal(expected, SpecValidator.ReadBadDebtBalance(encounter));
        Assert.Empty(SpecValidator.MappedProperties(encounter)!);
    }

    [Fact]
    public void AcceptsSpecWithRelationsAndModelProperties()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        var engine = new ModelGraphEngine(new BuilderContext(db));
        var spec = SpecValidator.Parse("""
            {
              "key":"test", "provider":{"state":"CA"}, "payor":{"alias":"SelfPay"},
              "encounters":[{"status":"Approved","charges":[{"hcpcs":"A0427","status":"Pending"}],"notes":[{"body":"fixture"}],"properties":{"isMedicallyNecessary":"true"}}],
              "entities":[{"type":"encounter_tag","linkTo":{"EncounterId":"encounter"},"values":{"key":"sample","value":"test"}}]
            }
            """, engine);

        Assert.Equal("test", spec.Key);
        Assert.Equal("SEED-SPEC-test", SpecValidator.Identity(spec.Key, Assert.Single(spec.Encounters), 0));
        Assert.Single(spec.Entities);
    }

    [Theory]
    [InlineData("""{"key":"test","encounters":[{}],"encoutners":[]}""", "$.encoutners")]
    [InlineData("""{"key":"test","encounters":[{"notes":[{"body":"x","pinnned":true}]}]}""", "$.encounters[0].notes[0].pinnned")]
    [InlineData("""{"key":"test","encounters":[{"status":"Wrong"}]}""", "encounters[0].status")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"hcpcs":"A0427","status":"Wrong"}]}]}""", "encounters[0].charges[0].status")]
    [InlineData("""{"key":"test","encounters":[{}],"provider":{"state":"ZZ"}}""", "provider.state")]
    [InlineData("""{"key":"test","encounters":[{"payor":{"alias":"invalid"}}]}""", "encounters[0].payor.alias")]
    [InlineData("""{"key":"test","entities":[{"type":"Label","linkTo":"missing"}]}""", "entities[0].linkTo")]
    public void RejectsInvalidSpec(string json, string path)
    {
        var error = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(json));

        Assert.Equal("invalid_spec", error.Error.Code);
        Assert.Equal(path, error.Error.Property);
    }
}
