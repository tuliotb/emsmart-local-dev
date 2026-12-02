using System.Reflection;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;

namespace EMSmart.Seeder.IntegrationTests;

public class RealisticPopulationPlanTests
{
    [Fact]
    public void Generate_ZeroCount_IsEmpty()
    {
        Assert.Empty(Generate(0, 1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void Generate_SmallCounts_IsCompleteAndClinicallyCoherent(int count)
    {
        var plan = Generate(count, 42);

        Assert.Equal(count, plan.Count);
        Assert.All(plan, item => Assert.True(Enum.IsDefined(item.Profile) && Enum.IsDefined(item.AgeBand)));
        AssertClinicalConstraints(plan);
    }

    [Theory]
    [InlineData(50, 10, 30, 8, 2)]
    [InlineData(1000, 200, 600, 150, 50)]
    public void Generate_NormalCounts_UsesExactAgeQuotas(int count, int geriatric, int adult, int pediatric, int infant)
    {
        var plan = Generate(count, 42);

        Assert.Equal(geriatric, plan.Count(item => item.AgeBand == SeedAgeBand.Geriatric));
        Assert.Equal(adult, plan.Count(item => item.AgeBand == SeedAgeBand.Adult));
        Assert.Equal(pediatric, plan.Count(item => item.AgeBand == SeedAgeBand.Pediatric));
        Assert.Equal(infant, plan.Count(item => item.AgeBand == SeedAgeBand.Infant));
        AssertClinicalConstraints(plan);

        Assert.DoesNotContain(plan, item => item.Profile == EncounterProfile.TraumaAls && item.AgeBand == SeedAgeBand.Adult);
    }

    [Fact]
    public void Generate_SameSeed_ProducesSameOrderedPlan()
    {
        Assert.Equal(Generate(50, 123), Generate(50, 123));
    }

    [Fact]
    public void Generate_DifferentSeeds_ChangesOrderButNotMix()
    {
        var first = Generate(50, 123);
        var second = Generate(50, 456);

        Assert.NotEqual(first, second);
        Assert.Equal(ProfileAndBandCounts(first), ProfileAndBandCounts(second));
    }

    private static List<(EncounterProfile Profile, SeedAgeBand AgeBand)> Generate(int count, int seed)
    {
        var method = typeof(EncounterOrchestrator).GetMethod(
            "GenerateRealisticPlan",
            BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(int), typeof(Random)]);

        Assert.NotNull(method);
        return ((IReadOnlyList<(EncounterProfile Profile, SeedAgeBand AgeBand)>)method.Invoke(null, [count, new Random(seed)])!).ToList();
    }

    private static void AssertClinicalConstraints(IEnumerable<(EncounterProfile Profile, SeedAgeBand AgeBand)> plan)
    {
        Assert.All(plan, item =>
        {
            if (item.Profile is EncounterProfile.CardiacEmergency or EncounterProfile.InterfacilityTransfer)
            {
                Assert.Equal(SeedAgeBand.Geriatric, item.AgeBand);
            }

            if (item.Profile == EncounterProfile.TraumaAls)
            {
                Assert.Contains(item.AgeBand, [SeedAgeBand.Pediatric, SeedAgeBand.Adult]);
            }

            if (item.AgeBand == SeedAgeBand.Infant)
            {
                Assert.Equal(EncounterProfile.RoutineBls, item.Profile);
            }

            if (item.AgeBand == SeedAgeBand.Pediatric)
            {
                Assert.Contains(item.Profile, [EncounterProfile.TraumaAls, EncounterProfile.RoutineBls]);
            }

            if (item.AgeBand == SeedAgeBand.Geriatric)
            {
                Assert.Contains(item.Profile, [
                    EncounterProfile.CardiacEmergency,
                    EncounterProfile.InterfacilityTransfer,
                    EncounterProfile.RespiratoryEmergency,
                    EncounterProfile.NeurologicalEmergency,
                    EncounterProfile.RoutineBls]);
            }
        });
    }

    private static Dictionary<(EncounterProfile Profile, SeedAgeBand AgeBand), int> ProfileAndBandCounts(IEnumerable<(EncounterProfile Profile, SeedAgeBand AgeBand)> plan) =>
        plan.GroupBy(item => item).ToDictionary(group => group.Key, group => group.Count());
}