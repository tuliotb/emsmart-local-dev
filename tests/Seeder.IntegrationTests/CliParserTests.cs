using EMSmart.Seeder.Cli;
using EMSmart.Seeder.Reporting;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class CliParserTests
{
    [Fact]
    public void RunAcceptsInlineSpecWithDryRunJsonModeAndSeed()
    {
        var command = Parse("run", "--spec", "{}", "--dry-run", "--json", "--mode", "append", "--seed", "-7");

        Assert.Equal("run", command.Verb);
        Assert.Equal("{}", command.SpecJson);
        Assert.True(command.DryRun);
        Assert.True(command.Json);
        Assert.Equal(SeedRunMode.Append, command.Mode);
        Assert.Equal(-7, command.Seed);
    }

    [Theory]
    [InlineData("reset-scenario", SeedRunMode.ResetScenario)]
    [InlineData("ResetScenario", SeedRunMode.ResetScenario)]
    [InlineData("upsert", SeedRunMode.Upsert)]
    public void RunAcceptsModesInKebabOrPascalCase(string mode, SeedRunMode expected)
    {
        Assert.Equal(expected, Parse("run", "--scenario", "dev-default", "--mode", mode, "--yes").Mode);
    }

    [Theory]
    [InlineData("--connection-string", "Host=localhost;Database=ems-dev")]
    [InlineData("--connection-string=Host=localhost;Database=ems-dev")]
    [InlineData("Host=localhost;Database=ems-dev")]
    public void RunAcceptsEveryConnectionStringForm(params string[] connection)
    {
        Assert.Equal("Host=localhost;Database=ems-dev", Parse(["run", "--scenario", "basic", .. connection]).ConnectionString);
    }

    [Theory]
    [InlineData("--spec", "{}")]
    [InlineData("--spec-file", "fixture.json")]
    [InlineData("--scenario", "basic")]
    public void ValidateAcceptsOneSourceAndJson(string option, string value)
    {
        var command = Parse("validate", option, value, "--json");

        Assert.True(command.Json);
        Assert.Equal(value, command.SpecJson ?? command.SpecPath ?? command.Scenario);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("schema-index")]
    public void CatalogCommandsAcceptJson(string verb)
    {
        Assert.True(Parse(verb, "--json").Json);
    }

    [Fact]
    public void SchemaAcceptsEntity()
    {
        Assert.Equal("EncounterTag", Parse("schema", "--entity", "EncounterTag").Entity);
    }

    [Fact]
    public void CleanAcceptsConfirmationAndConnectionString()
    {
        var command = Parse("clean", "--yes", "Host=localhost;Port=5433;Database=ems-dev");

        Assert.True(command.Yes);
        Assert.Equal("Host=localhost;Port=5433;Database=ems-dev", command.ConnectionString);
    }

    [Theory]
    [MemberData(nameof(InvalidCommands))]
    public void InvalidInputReturnsAnError(string[] args, string message)
    {
        var result = CliParser.Parse(args);

        Assert.Equal(CliParseOutcome.Error, result.Outcome);
        Assert.Contains(message, result.ErrorMessage);
    }

    public static TheoryData<string[], string> InvalidCommands => new()
    {
        { [], "A command is required." },
        { ["describe", "basic"], "Unknown command" },
        { ["rebuild"], "Unknown command" },
        { ["run"], "exactly one of --scenario" },
        { ["run", "--spec", "{}", "--scenario", "basic"], "exactly one of --scenario" },
        { ["run", "--recipe", "x.json"], "Unknown argument '--recipe'" },
        { ["run", "--scenario", "basic", "--param:count=1"], "Unknown argument" },
        { ["run", "--scenario", "basic", "--mode", "nope"], "Invalid mode 'nope'" },
        { ["run", "--scenario", "basic", "--seed", "x"], "Invalid seed value 'x'" },
        { ["run", "--scenario", "basic", "--yes", "--yes"], "--yes option may only be supplied once" },
        { ["run", "--scenario"], "--scenario option requires a value" },
        { ["run", "--scenario", "basic", "a", "b"], "connection string may only be supplied once" },
        { ["list", "extra"], "Unknown argument" },
        { ["validate", "--spec", "{}", "--dry-run"], "Unknown argument" },
        { ["help", "run"], "does not accept additional arguments" }
    };

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void HelpReturnsHelpOutcome(string verb)
    {
        Assert.Equal(CliParseOutcome.Help, CliParser.Parse([verb]).Outcome);
    }

    private static CliCommand Parse(params string[] args)
    {
        var result = CliParser.Parse(args);
        Assert.True(result.Outcome == CliParseOutcome.Success, result.ErrorMessage);
        return result.Command!;
    }
}
