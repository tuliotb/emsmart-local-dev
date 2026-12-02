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
            var result = await Program.Main(new[] { "run", "--scenario", "billing-rules", "--mode", "reset-scenario", "Host=localhost;Database=ems-dev;Username=test;Password=test" });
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
    public async Task UnsupportedModeIsRejectedBeforeConnectionOrResetPrompt()
    {
        var (exitCode, output, error) = await RunAsync(
            "run", "--scenario", "hcpcs-et-rule", "--mode", "reset-scenario", "--yes",
            "Host=unreachable.invalid;Database=ems-dev;Username=test;Password=test");

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Contains("does not support mode", error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Connecting", output, StringComparison.OrdinalIgnoreCase);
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