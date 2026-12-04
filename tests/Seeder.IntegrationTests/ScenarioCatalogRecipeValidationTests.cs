using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Scenarios;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

namespace EMSmart.Seeder.IntegrationTests;

public class ScenarioCatalogRecipeValidationTests
{
    [Fact]
    public void Catalog_ContainsCoreScenarioNames()
    {
        var catalog = new ScenarioCatalog();
        var names = catalog.List().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(2, names.Count);
        Assert.Contains("basic", names);
        Assert.Contains("realistic-population", names);
    }

    [Fact]
    public void RealisticPopulationAdvertisesResetScenario()
    {
        var catalog = new ScenarioCatalog();
        Assert.Contains("ResetScenario", catalog.Describe("realistic-population")!.SupportedModes);
        Assert.DoesNotContain("ResetScenario", catalog.Describe("basic")!.SupportedModes);
    }

    [Fact]
    public void RegistryScenarioMetadataMatchesEveryCanonicalDescriptor()
    {
        var (provider, dbContext) = DbContextFactory.Create("Host=localhost;Database=emsmart-local-test;Username=test;Password=test");
        try
        {
            var registry = new SeedScenarioRegistry(new BuilderContext(dbContext, seed: 1));
            foreach (var name in new[] { "basic", "realistic-population" })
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
}
