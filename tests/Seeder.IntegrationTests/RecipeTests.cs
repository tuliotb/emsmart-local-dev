using EMSmart.Seeder.Models;
using EMSmart.Seeder.Recipes;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

namespace EMSmart.Seeder.IntegrationTests;

public class RecipeTests
{
    [Fact]
    public void Load_PostTrackChangeRecipe_ReadsExpectedScenario()
    {
        var recipe = RecipeLoader.Load("billing-rules/post-track-change-default.json");

        Assert.Equal("post-track-change-rule-default", recipe.Name);
        Assert.Equal("post-track-change-rule", recipe.Scenario);
        Assert.NotEqual(0, recipe.FakerSeed);
    }

    [Theory]
    [InlineData("encounterCount\":1,\"encounterCount")]
    [InlineData("encounterCount\":1,\"ENCOUNTERCOUNT")]
    public void Load_RejectsDuplicateParameterNames(string duplicateProperties)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"name\":\"test\",\"description\":\"test\",\"scenario\":\"credit-posting\",\"parameters\":{\"" + duplicateProperties + "\":2}}");
            var exception = Assert.Throws<InvalidOperationException>(() => RecipeLoader.Load(path));
            Assert.Contains("Duplicate parameter", exception.Message);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("parameters")]
    [InlineData("Parameters")]
    public void Load_RejectsRepeatedRootParametersProperty(string repeatedName)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"name\":\"test\",\"description\":\"test\",\"scenario\":\"credit-posting\",\"parameters\":{\"encounterCount\":1},\"" + repeatedName + "\":{\"encounterCount\":2}}");
            var exception = Assert.Throws<InvalidOperationException>(() => RecipeLoader.Load(path));
            Assert.Contains("Duplicate parameters property", exception.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Merge_CliParameterOverridesRecipeParameter()
    {
        var recipe = new SeedRecipe
        {
            Name = "test",
            Description = "test",
            Scenario = "credit-posting",
            Mode = "Upsert",
            FakerSeed = 111,
            Tenant = "EMS|MC",
            Parameters = new Dictionary<string, object?> { ["encounterCount"] = 3 }
        };

        var request = new SeedRunRequest(
            Scenario: string.Empty,
            RecipePath: "recipe.json",
            Tenant: "EMS|MC",
            FakerSeed: 12345,
            Mode: SeedRunMode.Upsert,
            Parameters: new Dictionary<string, object?> { ["encounterCount"] = "7" },
            ConnectionString: "Host=localhost;Database=ems-dev");

        var merged = RecipeMerger.Merge(recipe, request);

        Assert.Equal("credit-posting", merged.Scenario);
        Assert.Equal(111, merged.FakerSeed);
        Assert.Equal("7", merged.Parameters["encounterCount"]);
    }

    [Fact]
    public void Merge_ExplicitDefaultLookingCliModeOverridesRecipeMode()
    {
        var recipe = new SeedRecipe
        {
            Name = "test",
            Description = "test",
            Scenario = "credit-posting",
            Mode = "reset-scenario",
            FakerSeed = 111,
            Tenant = "EMS|MC"
        };

        var request = new SeedRunRequest(
            Scenario: string.Empty,
            RecipePath: "recipe.json",
            Tenant: "EMS|MC",
            FakerSeed: 12345,
            Mode: SeedRunMode.Upsert,
            Parameters: new Dictionary<string, object?>(),
            ConnectionString: "Host=localhost;Database=ems-dev",
            ModeProvided: true);

        var merged = RecipeMerger.Merge(recipe, request);

        Assert.Equal(SeedRunMode.Upsert, merged.Mode);
    }

    [Fact]
    public void Merge_InvalidRecipeMode_Throws()
    {
        var recipe = new SeedRecipe
        {
            Name = "bad-mode",
            Description = "bad-mode",
            Scenario = "credit-posting",
            Mode = "oops",
            FakerSeed = 111,
            Tenant = "EMS|MC"
        };

        var request = new SeedRunRequest(
            Scenario: string.Empty,
            RecipePath: "recipe.json",
            Tenant: "EMS|MC",
            FakerSeed: 12345,
            Mode: SeedRunMode.Upsert,
            Parameters: new Dictionary<string, object?>(),
            ConnectionString: "Host=localhost;Database=ems-dev");

        var ex = Assert.Throws<InvalidOperationException>(() => RecipeMerger.Merge(recipe, request));
        Assert.Contains("invalid mode", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CuratedReferenceDataProfile_LoadsExpectedLocalDefaultConfig()
    {
        var profile = ReferenceDataProfileLoader.Load("local-default");

        Assert.Equal("local-default", profile.Name);
        Assert.Equal("local-default-v1", profile.SourceDirectory);
        Assert.Contains("test", profile.ExcludeNamePatterns, StringComparer.OrdinalIgnoreCase);
        Assert.True(profile.Tables["hcpcs_code"].IncludeAll);
        Assert.True(profile.Tables["diagnosis"].MaxRows < 500);
        Assert.True(profile.Tables["diagnosis"].ActiveOnly);
        Assert.NotEmpty(profile.Tables["diagnosis"].PreferredCodes);
        Assert.True(profile.Tables["payor"].MaxRows <= 50);
        Assert.True(profile.Tables["payor_modifier_override"].Skip);
    }

    [Fact]
    public void TryGetRequestedProfile_WithoutReferenceDataParameters_ReturnsFalse()
    {
        var result = ReferenceDataProfileLoader.TryGetRequestedProfile(new Dictionary<string, object?>(), out var profile);

        Assert.False(result);
        Assert.Equal(string.Empty, profile);
    }

    [Theory]
    [InlineData("referenceDataProfile", "local-default", true, "local-default")]
    [InlineData("referenceDataProfile", "none", false, "")]
    [InlineData("referenceDataProfile", "default", true, "local-default")]
    [InlineData("useReferenceData", "true", true, "local-default")]
    [InlineData("useReferenceData", "false", false, "")]
    public void TryGetRequestedProfile_ReturnsExpected(string key, string value, bool expectedResult, string expectedProfile)
    {
        var result = ReferenceDataProfileLoader.TryGetRequestedProfile(
            new Dictionary<string, object?> { [key] = value },
            out var profile);

        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedProfile, profile);
    }

    [Fact]
    public void Recipe_WithGeographicDistribution_ParameterAccepted()
    {
        var recipe = new SeedRecipe
        {
            Name = "geo-test",
            Description = "geo-test",
            Scenario = "realistic-population",
            Mode = "Upsert",
            FakerSeed = 111,
            Tenant = "EMS|MC",
            Parameters = new Dictionary<string, object?>
            {
                ["encounterCount"] = 5,
                ["referenceDataProfile"] = "local-default",
                ["geographicDistribution"] = true
            }
        };

        var request = new SeedRunRequest(
            Scenario: string.Empty,
            RecipePath: "recipe.json",
            Tenant: "EMS|MC",
            FakerSeed: 12345,
            Mode: SeedRunMode.Upsert,
            Parameters: new Dictionary<string, object?>(),
            ConnectionString: "Host=localhost;Database=ems-dev");

        var merged = RecipeMerger.Merge(recipe, request);

        Assert.Equal("realistic-population", merged.Scenario);
        Assert.Equal(true, merged.Parameters["geographicDistribution"]);
    }

    [Fact]
    public void CommittedRecipes_DoNotContainConnectionStrings()
    {
        var recipeFiles = RecipeLoader.ListRecipes();

        Assert.True(recipeFiles.Count >= 5);
        foreach (var file in recipeFiles)
        {
            var content = File.ReadAllText(ResolveRecipePath(file));
            Assert.DoesNotContain("ConnectionStrings", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Host=", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ResolveRecipePath(string relativeRecipePath)
    {
        var root = SeederPaths.FindToolingRoot() ?? throw new DirectoryNotFoundException("Could not find the tooling checkout.");
        return Path.Combine(root, "tools", "EMSmart.Seeder", "Recipes", relativeRecipePath);
    }
}
