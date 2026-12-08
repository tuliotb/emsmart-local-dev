using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Specs;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.IntegrationTests;

[Collection("Postgres")]
public sealed class BuiltInScenariosTests(PostgresFixture postgres)
{
    public static TheoryData<string> Scenarios()
    {
        var data = new TheoryData<string>();
        foreach (var entry in BuiltInScenarios.List())
        {
            data.Add(entry.Name);
        }
        return data;
    }

    [Fact]
    public void TheExpectedScenariosAreCheckedIn()
    {
        Assert.Equal(["basic", "billing-workflow", "dev-default", "mileage-reconciliation"], BuiltInScenarios.List().Select(entry => entry.Name));
        Assert.All(BuiltInScenarios.List(), entry => Assert.False(string.IsNullOrWhiteSpace(entry.Description), entry.Name));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void EveryEncounterIdentityLeavesRoomForTheAppendSuffix(string name)
    {
        var spec = SpecValidator.Parse(File.ReadAllText(BuiltInScenarios.Resolve(name).Path));

        for (var i = 0; i < spec.Encounters.Count; i++)
        {
            var appended = SpecValidator.Identity(spec.Key, spec.Encounters[i], i) + ":a123456";
            Assert.True(appended.Length <= 32, $"{appended} is {appended.Length} characters.");
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task AppendsACopyOfEveryEncounter(string name)
    {
        var spec = SpecValidator.Parse(await File.ReadAllTextAsync(BuiltInScenarios.Resolve(name).Path));
        var prefix = SpecValidator.IdentityPrefix + spec.Key;
        Task<int> OwnedAsync() => postgres.QueryAsync(db => db.Encounters
            .CountAsync(row => row.LegacyAccountId == prefix || row.LegacyAccountId!.StartsWith(prefix + ":")));
        Assert.True((await postgres.RunAsync(spec)).Succeeded);
        var before = await OwnedAsync();

        var appended = await postgres.RunAsync(spec, SeedRunMode.Append);

        Assert.True(appended.Succeeded, appended.Error?.ToString());
        Assert.Equal(spec.Encounters.Count, appended.Inserted);
        Assert.Equal(before + spec.Encounters.Count, await OwnedAsync());
    }

    [Fact]
    public void ScenariosAreReadFromTheSourceFolderSoNewFilesNeedNoRebuild()
    {
        var root = Path.Combine(Path.GetTempPath(), "seeder-scenarios-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = Path.Combine(root, "tools", "EMSmart.Seeder");
            var source = Path.Combine(project, "scenarios");
            var output = Path.Combine(project, "bin", "Debug", "net8.0");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(Path.Combine(output, "scenarios"));
            File.WriteAllText(Path.Combine(project, "EMSmart.Seeder.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(output, "scenarios", "old.json"), """{"key":"old","description":"Stale build copy."}""");
            File.WriteAllText(Path.Combine(source, "brand-new.json"), """{"key":"fresh","description":"Added after the build."}""");

            var directory = BuiltInScenarios.FindDirectory(output);

            Assert.Equal(source, directory);
            var entry = Assert.Single(BuiltInScenarios.List(directory));
            Assert.Equal(("brand-new", "fresh"), (entry.Name, entry.Key));
            // Outside a repository checkout, the copy next to the build is used.
            var published = Path.Combine(Path.GetTempPath(), "seeder-published-" + Guid.NewGuid().ToString("N"));
            Assert.Equal(Path.Combine(published, "scenarios"), BuiltInScenarios.FindDirectory(published));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheTestRunReadsTheRepositoryScenarios()
    {
        Assert.EndsWith(Path.Combine("tools", "EMSmart.Seeder", "scenarios"), BuiltInScenarios.Directory);
        Assert.DoesNotContain($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", BuiltInScenarios.Directory);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task ValidatesSeedsAndRerunsIdempotently(string name)
    {
        var spec = SpecValidator.Parse(await File.ReadAllTextAsync(BuiltInScenarios.Resolve(name).Path));
        var expectedEncounters = spec.Encounters.Count;

        var first = await postgres.RunAsync(spec);

        Assert.True(first.Succeeded, first.Error?.ToString());
        Assert.Equal(expectedEncounters, first.Entities.Encounters.Count);
        var prefix = SpecValidator.IdentityPrefix + spec.Key;
        var encounters = await postgres.QueryAsync(db => db.Encounters
            .CountAsync(row => row.LegacyAccountId == prefix || row.LegacyAccountId!.StartsWith(prefix + ":")));
        Assert.Equal(expectedEncounters, encounters);
        Assert.True(await postgres.QueryAsync(db => db.Providers.AnyAsync()));
        Assert.True(await postgres.QueryAsync(db => db.Payors.AnyAsync()));
        if (expectedEncounters > 0)
        {
            Assert.True(await postgres.QueryAsync(db => db.EncounterTransactions
                .AnyAsync(row => row.Encounter!.LegacyAccountId!.StartsWith(prefix + ":"))));
        }

        var second = await postgres.RunAsync(spec);

        Assert.True(second.Succeeded, second.Error?.ToString());
        Assert.Equal(0, second.Metrics["EncountersCreated"]);
        Assert.Equal(expectedEncounters, second.Reused);
        Assert.Equal(encounters, await postgres.QueryAsync(db => db.Encounters
            .CountAsync(row => row.LegacyAccountId == prefix || row.LegacyAccountId!.StartsWith(prefix + ":"))));
    }
}
