using EMSmart.Seeder.Cli;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.IntegrationTests;

public class CliParserTests
{
    [Fact]
    public void ParseRunAcceptsInlineSpecWithDryRunAndJson()
    {
        const string spec = """{"key":"test","encounters":[{}]}""";
        var command = ParseSuccess("run", "--spec", spec, "--dry-run", "--json");

        Assert.Equal(spec, command.SpecJson);
        Assert.True(command.DryRun);
        Assert.True(command.Json);
        Assert.Equal(SeedRunMode.Upsert, command.RunRequest?.Mode);
    }

    [Fact]
    public void ParseRunAcceptsSpecFileAndResetMode()
    {
        var command = ParseSuccess("run", "--spec-file", "fixture.json", "--mode", "reset-scenario", "--yes");

        Assert.Equal("fixture.json", command.SpecPath);
        Assert.Equal(SeedRunMode.ResetScenario, command.RunRequest?.Mode);
        Assert.True(command.YesFlag);
    }

    [Theory]
    [InlineData("--spec-file", "spec.json")]
    [InlineData("--scenario", "basic")]
    [InlineData("--recipe", "recipe.json")]
    public void ParseRunRejectsConflictingSources(string option, string value)
    {
        var result = CliParser.Parse(["run", "--spec", "{}", option, value]);

        Assert.Equal(CliParseOutcome.Error, result.Outcome);
    }

    [Theory]
    [InlineData("--spec", "{}")]
    [InlineData("--spec-file", "spec.json")]
    [InlineData("--recipe", "recipe.json")]
    public void ParseValidateAcceptsOneSourceAndJson(string option, string value)
    {
        var command = ParseSuccess("validate", option, value, "--json");

        Assert.Equal(value, command.SpecJson ?? command.SpecPath ?? command.RecipePath);
        Assert.True(command.Json);
        Assert.Null(command.RunRequest);
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("list")]
    public void ParseCatalogCommandsAcceptJson(string verb)
    {
        Assert.True(ParseSuccess(verb, "--json").Json);
    }

    [Fact]
    public void Parse_List_ReturnsListCommand()
    {
        var command = ParseSuccess("list");

        Assert.Equal("list", command.Verb);
        Assert.Null(command.RunRequest);
    }

    [Fact]
    public void Parse_Describe_ReturnsScenarioName()
    {
        var command = ParseSuccess("describe", "post-track-change-rule");

        Assert.Equal("describe", command.Verb);
        Assert.Equal("post-track-change-rule", command.ScenarioName);
    }

    [Theory]
    [InlineData(5111)]
    [InlineData(6123)]
    public void Parse_Ui_ReturnsConfiguredPort(int port)
    {
        var command = port == 5111
            ? ParseSuccess("ui")
            : ParseSuccess("ui", "--port", port.ToString());

        Assert.Equal("ui", command.Verb);
        Assert.Equal(port, command.UiPort);
    }

    [Fact]
    public void Parse_RunScenario_WithOverrides_ReturnsRunRequest()
    {
        var command = ParseSuccess(
            "run",
            "--scenario", "credit-posting",
            "--mode", "Append",
            "--seed", "9876",
            "--tenant", "EMS|MC",
            "--param:encounterCount=5",
            "Host=localhost;Database=ems-dev;Username=postgres;Password=root123");

        Assert.Equal("run", command.Verb);
        Assert.NotNull(command.RunRequest);
        Assert.Equal("credit-posting", command.RunRequest!.Scenario);
        Assert.Equal(SeedRunMode.Append, command.RunRequest.Mode);
        Assert.Equal(9876, command.RunRequest.FakerSeed);
        Assert.Equal("5", command.RunRequest.Parameters["encounterCount"]);
        Assert.Contains("Host=localhost", command.RunRequest.ConnectionString);
    }

    [Fact]
    public void Parse_RunRecipe_AllowsRecipeWithoutScenario()
    {
        var command = ParseSuccess("run", "--recipe", "recipes/example.json");

        Assert.Equal("run", command.Verb);
        Assert.Equal("recipes/example.json", command.RecipePath);
        Assert.Equal(string.Empty, command.RunRequest!.Scenario);
    }

    [Fact]
    public void Parse_RunScenario_AcceptsConnectionStringEqualsSyntax()
    {
        var command = ParseSuccess(
            "run",
            "--scenario", "credit-posting",
            "--connection-string=Host=localhost;Database=ems-dev;Username=postgres;Password=root123");

        Assert.Contains("Host=localhost", command.RunRequest!.ConnectionString);
    }

    [Fact]
    public void Parse_RunScenario_AcceptsKebabCaseResetScenarioMode()
    {
        var command = ParseSuccess(
            "run",
            "--scenario", "credit-posting",
            "--mode", "reset-scenario",
            "--yes");

        Assert.Equal(SeedRunMode.ResetScenario, command.RunRequest!.Mode);
        Assert.True(command.YesFlag);
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("rebuild")]
    public void Parse_DatabaseOperation_AcceptsConfirmationAndConnectionString(string verb)
    {
        var command = ParseSuccess(
            verb,
            "--yes",
            "--connection-string", "Host=127.0.0.1;Port=5433;Database=emsmart-local;Username=postgres;Password=root123");

        Assert.Equal(verb, command.Verb);
        Assert.True(command.YesFlag);
        Assert.Contains("Port=5433", command.ConnectionString);
    }

    [Theory]
    [MemberData(nameof(InvalidCommands))]
    public void Parse_InvalidInput_ReturnsErrorWithoutTerminatingProcess(string[] args, string expectedMessage)
    {
        var result = CliParser.Parse(args);

        Assert.Equal(CliParseOutcome.Error, result.Outcome);
        Assert.Null(result.Command);
        Assert.Contains(expectedMessage, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string[], string> InvalidCommands => new()
    {
        { Array.Empty<string>(), "command is required" },
        { new[] { "unknown" }, "Unknown command" },
        { new[] { "ui", "--port", "80" }, "between 1024" },
        { new[] { "ui", "--other", "5111" }, "Usage" },
        { new[] { "list", "extra" }, "does not accept" },
        { new[] { "describe" }, "exactly one" },
        { new[] { "describe", "one", "two" }, "exactly one" },
        { new[] { "run" }, "exactly one" },
        { new[] { "run", "--scenario" }, "requires a value" },
        { new[] { "run", "--scenario", "basic", "--recipe", "recipe.json" }, "exactly one" },
        { new[] { "run", "--scenario", "basic", "--seed", "abc" }, "Invalid seed" },
        { new[] { "run", "--scenario", "basic", "--mode", "unsafe" }, "Invalid mode" },
        { new[] { "run", "--scenario", "basic", "--unknown" }, "Unknown argument" },
        { new[] { "run", "--scenario", "basic", "--param:count=1", "--param:COUNT=2" }, "Duplicate parameter" },
        { new[] { "run", "--scenario", "basic", "--param:count" }, "must be" },
        { new[] { "run", "--scenario", "basic", "--connection-string", "one", "two" }, "only be supplied once" },
        { new[] { "clean", "--unknown" }, "Unknown argument" },
        { new[] { "rebuild", "--yes", "--yes" }, "only be supplied once" }
    };

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Parse_Help_ReturnsHelpOutcome(string verb)
    {
        var result = CliParser.Parse(new[] { verb });

        Assert.Equal(CliParseOutcome.Help, result.Outcome);
        Assert.Null(result.Command);
    }

    [Fact]
    public void ParameterOverrideTracker_RejectsExactAndCaseVariantDuplicates()
    {
        var parameters = new Dictionary<string, object?>();
        Assert.True(ParameterOverrideTracker.TryAdd(parameters, "encounterCount", "1"));
        Assert.False(ParameterOverrideTracker.TryAdd(parameters, "encounterCount", "2"));
        Assert.False(ParameterOverrideTracker.TryAdd(parameters, "ENCOUNTERCOUNT", "2"));
    }

    private static CliCommand ParseSuccess(params string[] args)
    {
        var result = CliParser.Parse(args);
        Assert.Equal(CliParseOutcome.Success, result.Outcome);
        return Assert.IsType<CliCommand>(result.Command);
    }
}
