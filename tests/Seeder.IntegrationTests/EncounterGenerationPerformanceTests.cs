using System.Reflection;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;

namespace EMSmart.Seeder.IntegrationTests;

public class EncounterGenerationPerformanceTests
{
    [Fact]
    public void PickWithoutReplacement_IsDeterministic_DoesNotMutateSource_AndHasNoDuplicates()
    {
        var source = Enumerable.Range(1, 20).ToList();

        var first = Pick(source, 8, 123);
        var second = Pick(source, 8, 123);

        Assert.Equal(first, second);
        Assert.Equal(8, first.Count);
        Assert.Equal(8, first.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 20), source);
    }

    [Fact]
    public void PickWithoutReplacement_ClampsToAvailableItems()
    {
        var source = new[] { 1, 2, 3 };

        var selected = Pick(source, 10, 42);

        Assert.Equal(3, selected.Count);
        Assert.Equal(3, selected.Distinct().Count());
    }

    private static List<int> Pick(IReadOnlyList<int> source, int count, int seed)
    {
        var method = typeof(EncounterOrchestrator).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(candidate => candidate.Name == "PickWithoutReplacement" && candidate.IsGenericMethodDefinition);

        Assert.NotNull(method);
        return (List<int>)method.MakeGenericMethod(typeof(int)).Invoke(null, [source, count, new Random(seed)])!;
    }
}