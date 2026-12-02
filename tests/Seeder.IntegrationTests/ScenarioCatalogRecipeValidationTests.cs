using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Models;
using EMSmart.Seeder.Recipes;
using EMSmart.Seeder.Scenarios;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios.SpecificRules;

namespace EMSmart.Seeder.IntegrationTests;

public class ScenarioCatalogRecipeValidationTests
{
    [Fact]
    public void Catalog_ContainsMvpScenarioNames()
    {
        var catalog = new ScenarioCatalog();
        var names = catalog.List().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("billing-rules", names);
        Assert.Contains("post-track-change-rule", names);
        Assert.Contains("payor-state", names);
        Assert.Contains("air-transport-narrative-rule", names);
        Assert.Contains("credit-posting", names);
        Assert.Contains("encounter-advancement", names);
        Assert.Contains("realistic-population", names);
    }

    [Fact]
    public void MvpDeterministicScenariosAdvertiseResetScenario()
    {
        var catalog = new ScenarioCatalog();

        Assert.Contains("ResetScenario", catalog.Describe("billing-rules")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("post-track-change-rule")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("payor-state")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("credit-posting")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("encounter-advancement")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("realistic-population")!.SupportedModes);
        Assert.Contains("ResetScenario", catalog.Describe("air-transport-narrative-rule")!.SupportedModes);
    }

    [Fact]
    public void LegacyAppendOnlyScenarios_DoNotAdvertiseUpsertOrResetScenario()
    {
        var catalog = new ScenarioCatalog();

        Assert.Equal(new[] { nameof(SeedRunMode.Append) }, catalog.Describe("hcpcs-et-rule")!.SupportedModes);
        Assert.Equal(new[] { nameof(SeedRunMode.Append) }, catalog.Describe("bls-als-rule")!.SupportedModes);
    }

    [Fact]
    public void RegistryScenarioMetadataMatchesEveryCanonicalDescriptor()
    {
        var (provider, dbContext) = DbContextFactory.Create("Host=localhost;Database=emsmart-local-test;Username=test;Password=test");
        try
        {
            var registry = new SeedScenarioRegistry(new BuilderContext(dbContext, seed: 1));
            var canonicalNames = new[]
            {
                "basic", "billing-rules", "post-track-change-rule", "medicare-payor-state-rule",
                "hcpcs-et-rule", "bls-als-rule", "air-transport-narrative-rule", "credit-posting", "encounter-advancement", "realistic-population"
            };

            foreach (var name in canonicalNames)
            {
                var descriptor = registry.Describe(name)!;
                var scenario = registry.Get(name)!;
                Assert.Equal(descriptor.Name, scenario.Name);
                Assert.Equal(descriptor.Description, scenario.Description);
                Assert.Equal(descriptor.Parameters, scenario.Parameters);
                Assert.Equal(descriptor.SupportedModes, scenario.SupportedModes);
            }
        }
        finally
        {
            dbContext.Dispose();
            provider.Dispose();
        }
    }

    [Fact]
    public void ScenarioImplementationsConsumeCanonicalRegistryDefaults()
    {
        var (provider, dbContext) = DbContextFactory.Create("Host=localhost;Database=emsmart-local-test;Username=test;Password=test");
        try
        {
            var builderContext = new BuilderContext(dbContext, seed: 1);
            var registry = new SeedScenarioRegistry();
            var medicare = (ISeedScenario)new MedicarePayorStateRuleScenario(builderContext);
            var hcpcs = (ISeedScenario)new HcpcsEtRuleScenario(builderContext);

            Assert.Equal(3, Assert.Single(registry.Describe("medicare-payor-state-rule")!.Parameters, p => p.Name == "encounterCount").DefaultValue);
            Assert.Equal(registry.Describe("medicare-payor-state-rule")!.Parameters, medicare.Parameters);
            Assert.Equal(3, Assert.Single(registry.Describe("hcpcs-et-rule")!.Parameters, p => p.Name == "encounterCount").DefaultValue);
            Assert.Equal(registry.Describe("hcpcs-et-rule")!.Parameters, hcpcs.Parameters);
        }
        finally
        {
            dbContext.Dispose();
            provider.Dispose();
        }
    }

    [Fact]
    public void AllCommittedRecipes_ReferenceKnownScenariosAndModes()
    {
        var catalog = new ScenarioCatalog();
        var recipeFiles = RecipeLoader.ListRecipes();

        Assert.True(recipeFiles.Count >= 5);
        foreach (var recipeFile in recipeFiles)
        {
            var recipe = RecipeLoader.Load(recipeFile);
            Assert.True(catalog.Contains(recipe.Scenario), $"Recipe {recipeFile} references unknown scenario {recipe.Scenario}");

            var normalizedMode = recipe.Mode.Equals("reset-scenario", StringComparison.OrdinalIgnoreCase)
                ? nameof(SeedRunMode.ResetScenario)
                : recipe.Mode;
            Assert.True(Enum.TryParse<SeedRunMode>(normalizedMode, ignoreCase: true, out var parsedMode), $"Recipe {recipeFile} has invalid mode {recipe.Mode}");
            var descriptor = catalog.Describe(recipe.Scenario)!;
            Assert.Contains(parsedMode.ToString(), descriptor.SupportedModes);

            var allowedParameters = descriptor.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknownParameters = recipe.Parameters.Keys.Where(p => !allowedParameters.Contains(p)).ToList();
            Assert.Empty(unknownParameters);
        }
    }
}