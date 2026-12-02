using System.Text.Json;
using EMSmart.Seeder.Scenarios;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SeedScenarioParameterValidatorTests
{
    private static SeedScenarioDescriptor Realistic => new ScenarioCatalog().Describe("realistic-population")!;
    private static SeedScenarioDescriptor Billing => new ScenarioCatalog().Describe("billing-rules")!;
    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    [Fact]
    public void AcceptsCanonicalCasingAndNormalizesValues()
    {
        var raw = new Dictionary<string, object?> { ["ENCOUNTERCOUNT"] = "10", ["mixStrategy"] = "cardiacfocus", ["geographicDistribution"] = "true" };
        Assert.True(SeedScenarioParameterValidator.TryValidate(Realistic, raw, out var values, out _));
        Assert.Equal(10, Assert.IsType<int>(values["encounterCount"]));
        Assert.Equal("CardiacFocus", Assert.IsType<string>(values["mixStrategy"]));
        Assert.True(Assert.IsType<bool>(values["geographicDistribution"]));
    }

    [Fact]
    public void RejectsDuplicateCaseAndUnknownKeys()
    {
        var duplicate = new Dictionary<string, object?> { ["encounterCount"] = 1, ["ENCOUNTERCOUNT"] = 2 };
        Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, duplicate, out _, out var duplicateError));
        Assert.Contains("Duplicate", duplicateError);
        Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["unknown"] = 1 }, out _, out var unknownError));
        Assert.Contains("does not support", unknownError);
    }

    [Theory]
    [InlineData(1)]
    [InlineData("1")]
    public void AcceptsIntClrAndCliValues(object value) => AssertAcceptedInt(value);

    [Fact]
    public void AcceptsJsonInt() => AssertAcceptedInt(Json("1"));

    [Theory]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    public void RejectsInvalidIntStrings(string value) => AssertRejectedInt(value);

    [Fact]
    public void RejectsNonIntegralOrObjectInts()
    {
        foreach (var value in new object?[] { 1.0, 1m, true, new object(), Json("1.5"), Json("2147483648") })
        {
            AssertRejectedInt(value);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData("false")]
    public void AcceptsBoolClrAndCliValues(object value)
    {
        Assert.True(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["geographicDistribution"] = value }, out var values, out _));
        Assert.IsType<bool>(values["geographicDistribution"]);
    }

    [Fact]
    public void AcceptsJsonBoolAndRejectsMalformedBool()
    {
        Assert.True(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["geographicDistribution"] = Json("true") }, out var values, out _));
        Assert.True(Assert.IsType<bool>(values["geographicDistribution"]));
        foreach (var value in new object?[] { "yes", 1, new object(), Json("\"true\"") })
        {
            Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["geographicDistribution"] = value }, out _, out _));
        }
    }

    [Fact]
    public void AcceptsStringClrAndJsonAndRejectsNonStrings()
    {
        foreach (var value in new object?[] { "ALS", Json("\"BLS\"") })
        {
            Assert.True(SeedScenarioParameterValidator.TryValidate(new ScenarioCatalog().Describe("bls-als-rule")!, new Dictionary<string, object?> { ["levelOfService"] = value }, out var values, out _));
            Assert.IsType<string>(values["levelOfService"]);
        }
        foreach (var value in new object?[] { 1, true, new object(), Json("1") })
        {
            Assert.False(SeedScenarioParameterValidator.TryValidate(new ScenarioCatalog().Describe("bls-als-rule")!, new Dictionary<string, object?> { ["levelOfService"] = value }, out _, out _));
        }
    }

    [Fact]
    public void EnforcesChoicesCountsDefaultsRequiredAndDefinitionTypes()
    {
        Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["mixStrategy"] = "invalid" }, out _, out _));
        Assert.False(SeedScenarioParameterValidator.TryValidate(new ScenarioCatalog().Describe("bls-als-rule")!, new Dictionary<string, object?> { ["levelOfService"] = "invalid" }, out _, out _));
        Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["encounterCount"] = 0 }, out _, out _));
        AssertAcceptedInt(1000);
        AssertRejectedInt(1001);
        Assert.True(SeedScenarioParameterValidator.TryValidate(Billing, new Dictionary<string, object?>(), out _, out _));
        Assert.False(SeedScenarioParameterValidator.TryValidate(Billing, new Dictionary<string, object?> { ["postApprovalCount"] = 1000, ["postCreationCount"] = 1 }, out _, out _));
        var required = new SeedScenarioDescriptor("required", "", new[] { new SeedParameterDefinition("value", "string", null, "", true) }, Array.Empty<string>());
        Assert.False(SeedScenarioParameterValidator.TryValidate(required, new Dictionary<string, object?>(), out _, out _));
        var unsupported = new SeedScenarioDescriptor("unsupported", "", new[] { new SeedParameterDefinition("value", "decimal", null, "", false) }, Array.Empty<string>());
        Assert.False(SeedScenarioParameterValidator.TryValidate(unsupported, new Dictionary<string, object?> { ["value"] = "1" }, out _, out _));
    }

    [Fact]
    public void PostTrackChangeRule_AppliesThreeBucketMultiplierToCountsAndDefaults()
    {
        var descriptor = new ScenarioCatalog().Describe("post-track-change-rule")!;
        Assert.True(SeedScenarioParameterValidator.TryValidate(descriptor, new Dictionary<string, object?>(), out _, out _));
        Assert.True(SeedScenarioParameterValidator.TryValidate(descriptor, new Dictionary<string, object?> { ["encounterCount"] = 333 }, out _, out _));
        Assert.False(SeedScenarioParameterValidator.TryValidate(descriptor, new Dictionary<string, object?> { ["encounterCount"] = 334 }, out _, out _));
    }

    private static void AssertAcceptedInt(object value) => Assert.True(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["encounterCount"] = value }, out var values, out _) && values["encounterCount"] is int);
    private static void AssertRejectedInt(object? value) => Assert.False(SeedScenarioParameterValidator.TryValidate(Realistic, new Dictionary<string, object?> { ["encounterCount"] = value }, out _, out _));
}