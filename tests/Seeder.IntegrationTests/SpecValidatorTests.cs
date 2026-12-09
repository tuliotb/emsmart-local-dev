using System.Text.Json;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Specs;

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
        var engine = new ModelGraphEngine(new SeedContext(db));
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

    [Fact]
    public void AcceptsMultiPayorsAndCreditsWithDenialCodes()
    {
        var spec = SpecValidator.Parse("""
            {
              "key": "fin-case",
              "encounters": [{
                "status": "Pending",
                "payors": [
                  { "name": "Primary Plan", "alias": "Commercial" },
                  { "name": "Secondary Plan", "alias": "Medicare" }
                ],
                "charges": [
                  { "key": "base", "hcpcs": "A0428", "quantity": 1, "unitPrice": 200.00 },
                  { "key": "miles", "hcpcs": "A0425", "quantity": 2.6, "unitPrice": 10.00 }
                ],
                "credits": [
                  { "amount": 50.00, "type": "Payment", "chargeKey": "base" },
                  { "amount": 10.00, "type": "Manual_Contractual_Allowance", "chargeKey": "miles", "denialCodes": ["CO45", "CO97"] }
                ]
              }]
            }
            """);

        var encounter = Assert.Single(spec.Encounters);
        Assert.Equal(2, encounter.Payors.Count);
        Assert.Equal(2, encounter.Credits.Count);
        Assert.Equal(["CO45", "CO97"], encounter.Credits[1].DenialCodes);
    }

    [Theory]
    [InlineData("""{"key":"test","encounters":[{}],"encoutners":[]}""", "$.encoutners")]
    [InlineData("""{"key":"test","encounters":[{"notes":[{"body":"x","pinnned":true}]}]}""", "$.encounters[0].notes[0].pinnned")]
    [InlineData("""{"key":"test","encounters":[{"status":"Wrong"}]}""", "encounters[0].status")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"hcpcs":"A0427","status":"Wrong"}]}]}""", "encounters[0].charges[0].status")]
    [InlineData("""{"key":"test","encounters":[{}],"provider":{"state":"ZZ"}}""", "provider.state")]
    [InlineData("""{"key":"test","encounters":[{"payor":{"alias":"invalid"}}]}""", "encounters[0].payor.alias")]
    [InlineData("""{"key":"test","encounters":[{"payor":{"alias":"Medicare"},"payors":[{"alias":"Commercial"}]}]}""", "encounters[0].payors")]
    [InlineData("""{"key":"test","encounters":[{"credits":[{"amount":10.00}]}]}""", "encounters[0].credits")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"key":"a","hcpcs":"A0428"}],"credits":[{"amount":10.00,"chargeKey":"missing"}]}]}""", "encounters[0].credits[0].chargeKey")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"key":"dup","hcpcs":"A0428"},{"key":"dup","hcpcs":"A0425"}]}]}""", "encounters[0].charges[1].key")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"hcpcs":"A0428"}],"credits":[{"amount":0}]}]}""", "encounters[0].credits[0].amount")]
    [InlineData("""{"key":"test","entities":[{"type":"Label","linkTo":"missing"}]}""", "entities[0].linkTo")]
    [InlineData("""{"key":"test"}""", "encounters/entities")]
    [InlineData("""{"key":"has space","encounters":[{}]}""", "key")]
    [InlineData("""{"key":"abcdefghijklmnopqrstuvw","encounters":[{}]}""", "key")]
    [InlineData("""{"key":"abcdefghijklmnop","encounters":[{"key":"abcdefg"}]}""", "encounters[0].key")]
    [InlineData("""{"key":"test","provider":{"properties":{"id":5}},"encounters":[{}]}""", "provider.properties.id")]
    [InlineData("""{"key":"test","encounters":[{"payors":[{"name":"X","properties":{"Id":1}}]}]}""", "encounters[0].payors[0].properties.Id")]
    [InlineData("""{"key":"test","encounters":[{"properties":{"legacyAccountId":"x"}}]}""", "encounters[0].properties.legacyAccountId")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"hcpcs":"A04250"}]}]}""", "encounters[0].charges")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"key":"a","hcpcs":"A0428"}],"credits":[{"amount":1,"type":"Bogus"}]}]}""", "encounters[0].credits[0].type")]
    [InlineData("""{"key":"test","encounters":[{"charges":[{"key":"a","hcpcs":"A0428"}],"credits":[{"amount":1,"denialCodes":[""]}]}]}""", "encounters[0].credits[0].denialCodes")]
    public void RejectsInvalidSpec(string json, string path)
    {
        var error = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(json));

        Assert.Equal("invalid_spec", error.Error.Code);
        Assert.Equal(path, error.Error.Property);
    }

    [Fact]
    public void AcceptsABaselineOnlySpecWithDescription()
    {
        var spec = SpecValidator.Parse("""{"key":"basic","description":"Lookups only","provider":{"name":"Capital City EMS"}}""");

        Assert.Equal("Lookups only", spec.Description);
        Assert.Empty(spec.Encounters);
    }

    [Fact]
    public void AcceptsTheLongestKeysThatFitTheIdentity()
    {
        var spec = SpecValidator.Parse("""{"key":"abcdefghijklmnop","encounters":[{"key":"abcde"}]}""");

        Assert.Equal(32, SpecValidator.Identity(spec.Key, spec.Encounters[0], 0).Length);
    }

    [Fact]
    public void ValidatesProviderAndPayorPropertiesAgainstTheModel()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        var engine = new ModelGraphEngine(new SeedContext(db));

        var spec = SpecValidator.Parse("""
            {
              "key": "props",
              "provider": { "name": "Prop EMS", "properties": { "isAcceptingMileageOnlyCharges": true } },
              "encounters": [{
                "payors": [{ "name": "Whole Miles", "properties": { "isFractionalMileageAccepted": false } }],
                "charges": [{ "hcpcs": "A0425" }],
                "credits": [{ "amount": 1.00, "payor": { "alias": "Medicare", "properties": { "isEnabled": true } } }]
              }]
            }
            """, engine);
        Assert.True(spec.Provider!.Properties!["isAcceptingMileageOnlyCharges"].GetBoolean());
        Assert.False(spec.Encounters[0].Payors[0].Properties!["isFractionalMileageAccepted"].GetBoolean());

        var unknown = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(
            """{"key":"props","provider":{"properties":{"notAColumn":1}},"encounters":[{}]}""", engine));
        Assert.Equal("Provider", unknown.Error.Entity);
        Assert.Equal("notAColumn", unknown.Error.Property);

        var wrongType = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(
            """{"key":"props","payor":{"properties":{"isFractionalMileageAccepted":"maybe"}},"encounters":[{}]}""", engine));
        Assert.Equal("Payor", wrongType.Error.Entity);
    }

    [Fact]
    public void AcceptsStringShorthandForProviderAndPayorAndRejectsUnknownFieldsWithHint()
    {
        var spec = SpecValidator.Parse("""
            {
              "key": "shorthand",
              "provider": "Alpha EMS",
              "payor": "MEDICARE",
              "encounters": [
                {
                  "key": "e1",
                  "provider": "Beta EMS",
                  "payors": ["MEDICAID", { "name": "BLUE CROSS COMMERCIAL", "state": "NC" }],
                  "charges": [{ "hcpcs": "A0429" }],
                  "credits": [{ "amount": 50.00, "payor": "MEDICARE" }]
                }
              ]
            }
            """);

        Assert.Equal("Alpha EMS", spec.Provider!.Name);
        Assert.Equal("MEDICARE", spec.Payor!.Name);
        Assert.Equal("Beta EMS", spec.Encounters[0].Provider!.Name);
        Assert.Equal(["MEDICAID", "BLUE CROSS COMMERCIAL"], spec.Encounters[0].Payors.Select(p => p.Name).ToArray());
        Assert.Equal("MEDICARE", spec.Encounters[0].Credits[0].Payor!.Name);

        var invalid = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(
            """{"key":"shorthand","payor":{"unknownField":"x"},"encounters":[{}]}"""));
        Assert.Equal("invalid_spec", invalid.Error.Code);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Error.Hint));

        var badEntity = Assert.Throws<SeedValidationException>(() => SpecValidator.Parse(
            """{"key":"bad-ent","entities":[{"entity":"PatientCoverage"}]}"""));
        Assert.Equal("invalid_spec", badEntity.Error.Code);
        Assert.Contains("\"type\"", badEntity.Error.Hint);
        Assert.Contains("\"linkTo\"", badEntity.Error.Hint);
        Assert.Contains("\"values\"", badEntity.Error.Hint);
    }

    [Fact]
    public void SchemaSearchFindsEntitiesByClrNameOrTableName()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(EntitySchema.Search("vital"));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var entities = doc.RootElement.GetProperty("entities").EnumerateArray()
            .Select(item => item.GetProperty("entity").GetString()).ToArray();
        Assert.Contains("EncounterVitalSign", entities);

        var coverageJson = System.Text.Json.JsonSerializer.Serialize(EntitySchema.Describe("PatientCoverage"));
        using var coverageDoc = System.Text.Json.JsonDocument.Parse(coverageJson);
        var payorTypeProp = coverageDoc.RootElement.GetProperty("properties").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "PayorTypeId");
        Assert.Equal("payor_type", payorTypeProp.GetProperty("column").GetString());
    }
}
