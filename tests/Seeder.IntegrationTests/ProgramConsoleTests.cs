using System.Text.Json;
using EMSmart.Seeder;

namespace EMSmart.Seeder.IntegrationTests;

[Collection("Console global")]
public sealed class ProgramConsoleTests
{
    [Fact]
    public async Task Help_PrintsUsageAndReturnsZero()
    {
        var (exitCode, output, error) = await RunAsync("--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("EMSmart Local Seeder", output);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData("list", "scenarios")]
    [InlineData("schema", "values")]
    public async Task MachineReadableCatalogIsOneJsonObject(string verb, string property)
    {
        var (exitCode, output, error) = await RunAsync(verb, "--json");

        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        using var json = JsonDocument.Parse(output);
        Assert.True(json.RootElement.TryGetProperty(property, out _));
    }

    [Theory]
    [InlineData("ApprovalRuleCheck")]
    [InlineData("APPROVAL_RULE_CHECK")]
    public async Task SchemaDescribesAnEntityOffline(string name)
    {
        var (exitCode, output, error) = await RunAsync("schema", "--entity", name, "--json");

        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        using var document = JsonDocument.Parse(output);
        var schema = document.RootElement;
        Assert.Equal("ApprovalRuleCheck", schema.GetProperty("entity").GetString());
        Assert.Equal("approval_rule_check", schema.GetProperty("table").GetString());
        Assert.Equal("Id", Assert.Single(schema.GetProperty("primaryKey").EnumerateArray()).GetString());
        var outcome = Assert.Single(schema.GetProperty("properties").EnumerateArray(),
            property => property.GetProperty("name").GetString() == "Outcome");
        Assert.Equal("outcome", outcome.GetProperty("column").GetString());
        Assert.True(outcome.GetProperty("required").GetBoolean());
        Assert.Contains(outcome.GetProperty("enumValues").EnumerateArray(), value => value.GetString() == "Checked");
        Assert.Equal("Encounter", Assert.Single(schema.GetProperty("foreignKeys").EnumerateArray())
            .GetProperty("principalEntity").GetString());
    }

    [Fact]
    public async Task SchemaSuggestsTheClosestEntityForAnUnknownName()
    {
        var (exitCode, output, _) = await RunAsync("schema", "--entity", "ApprovalRuleChek", "--json");

        Assert.Equal(1, exitCode);
        using var document = JsonDocument.Parse(output);
        var error = document.RootElement.GetProperty("error");
        Assert.Equal("unknown_entity", error.GetProperty("code").GetString());
        Assert.Contains("ApprovalRuleCheck", error.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task SchemaExampleParsesAsAValidSeedSpec()
    {
        var (exitCode, output, _) = await RunAsync("schema", "--json");

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(output);
        var example = Specs.SpecValidator.Parse(document.RootElement.GetProperty("example").GetRawText());
        Assert.NotNull(example.Provider);
        Assert.NotNull(example.Payor);
        Assert.Single(example.Encounters);
        Assert.Equal("approved", Assert.Single(example.Entities).LinkTo.GetString());
    }

    [Fact]
    public async Task ValidateReturnsStructuredErrorsWithoutConnecting()
    {
        var (exitCode, output, _) = await RunAsync("validate", "--spec",
            """{"key":"test","encounters":[{"status":"Wrong"}]}""", "--json");

        Assert.Equal(1, exitCode);
        using var json = JsonDocument.Parse(output);
        var error = json.RootElement.GetProperty("error");
        Assert.Equal("invalid_spec", error.GetProperty("code").GetString());
        Assert.Equal("encounters[0].status", error.GetProperty("property").GetString());
    }

    [Theory]
    [InlineData()]
    [InlineData("run", "--scenario", "basic", "--seed", "not-a-number")]
    public async Task InvalidInput_ReturnsOneWithoutTerminatingProcess(params string[] args)
    {
        var (exitCode, _, error) = await RunAsync(args);

        Assert.Equal(1, exitCode);
        Assert.Contains("Error:", error);
    }

    [Theory]
    [InlineData("no")]
    [InlineData("")]
    public async Task ResetScenarioDeclinedOrEof_ReturnsTwoBeforeDatabaseConnection(string input)
    {
        var originalIn = Console.In;
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            Console.SetIn(new StringReader(input));
            Console.SetOut(new StringWriter());
            Console.SetError(new StringWriter());
            var result = await Program.Main(new[] { "run", "--scenario", "basic", "--mode", "reset-scenario", "Host=localhost;Database=ems-dev;Username=test;Password=test" });
            Assert.Equal(2, result);
        }
        finally
        {
            Console.SetIn(originalIn);
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task ListShowsEveryBuiltInScenarioWithItsDescription()
    {
        var (exitCode, output, _) = await RunAsync("list", "--json");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(output);
        var scenarios = json.RootElement.GetProperty("scenarios").EnumerateArray()
            .ToDictionary(row => row.GetProperty("name").GetString()!, row => row);
        Assert.Equal(["basic", "billing-workflow", "dev-default", "mileage-reconciliation"], scenarios.Keys.Order());
        Assert.All(scenarios.Values, row => Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("description").GetString())));
        Assert.Equal("billwf", scenarios["billing-workflow"].GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("dev-default", "dev")]
    [InlineData("billwf", "billwf")]
    [InlineData("mileage-reconciliation", "mile")]
    public async Task ValidateResolvesScenarioByFileNameOrKey(string name, string key)
    {
        var (exitCode, output, _) = await RunAsync("validate", "--scenario", name, "--json");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("scenario", json.RootElement.GetProperty("kind").GetString());
        Assert.Equal(key, json.RootElement.GetProperty("key").GetString());
    }

    [Fact]
    public async Task UnknownScenarioListsTheAvailableOnes()
    {
        var (exitCode, output, _) = await RunAsync("run", "--scenario", "realistic-population", "--json");

        Assert.Equal(1, exitCode);
        using var json = JsonDocument.Parse(output);
        var error = json.RootElement.GetProperty("error");
        Assert.Equal("unknown_scenario", error.GetProperty("code").GetString());
        Assert.Contains("dev-default", error.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task SchemaIndexListsEveryEntityOffline()
    {
        var (exitCode, output, _) = await RunAsync("schema-index", "--json");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(output);
        Assert.Contains(json.RootElement.EnumerateArray(), row => row.GetProperty("entity").GetString() == "Encounter");
    }

    [Fact]
    public async Task RunRejectsANonLocalTargetBeforeConnecting()
    {
        var (exitCode, output, _) = await RunAsync("run", "--scenario", "basic", "--json",
            "--connection-string", "Host=db.example.com;Database=ems-dev;Username=test;Password=secret-value");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("secret-value", output);
        using var json = JsonDocument.Parse(output);
        Assert.False(json.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Contains("rejected the target host", json.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task CleanIsRestrictedToTheLocalDockerDatabase()
    {
        var (exitCode, _, error) = await RunAsync("clean", "--yes", "Host=localhost;Port=5432;Database=ems-dev");

        Assert.Equal(1, exitCode);
        Assert.Contains("port 5433", error);
    }

    [Fact]
    public void CommandLineWarningNeverPrintsConnectionString()
    {
        const string secret = "Host=localhost;Password=unique-secret-42";
        var originalError = Console.Error;
        var error = new StringWriter();
        try
        {
            Console.SetError(error);
            ConnectionStringWarning.PrintIfSupplied(secret);
            Assert.Contains("EMSEEDER_CONNECTION", error.ToString());
            Assert.DoesNotContain(secret, error.ToString());
        }
        finally { Console.SetError(originalError); }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exitCode = await Program.Main(args);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}