using System.Text.Json;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class DatabaseSafetyTests
{
    [Theory]
    [InlineData("emsmart-local")]
    [InlineData("emsmart_agent-lab-local")]
    [InlineData("Db1")]
    public void AcceptsLocalDatabaseNames(string name)
    {
        Assert.Equal(name, Postgres.RequireSafeDatabase(name));
        Assert.Equal($"\"{name}\"", Postgres.Identifier(name));
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("Template0")]
    [InlineData("template1")]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("a\"; DROP DATABASE x;--")]
    [InlineData("a/b")]
    [InlineData("a.b")]
    [InlineData("safe\n")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijkl")]
    public void RejectsUnsafeDatabaseNamesBeforeGeneratingSql(string name)
    {
        Assert.Throws<CliException>(() => Postgres.RequireSafeDatabase(name));
        Assert.Throws<CliException>(() => Postgres.Identifier(name));
    }

    [Fact]
    public void SeederAndBundlesUseTheLocalDockerConnection()
    {
        Assert.StartsWith("Host=127.0.0.1;Port=5433;Database=lab;Username=postgres;", Postgres.ConnectionString("lab"));
        Assert.Throws<CliException>(() => Postgres.ConnectionString("lab;Host=example.com"));
    }

    [Theory]
    [InlineData("local-v1", false, false)]
    [InlineData("local-v1", true, false)]
    [InlineData("", true, true)]
    [InlineData("other", true, true)]
    public void PopulatedDatabaseNeedsAnExistingMarkerOrExplicitAdoption(string marker, bool adopt, bool needsMarker)
    {
        Assert.Equal(needsMarker, Postgres.NeedsAdoption("lab", marker, adopt));
    }

    [Theory]
    [InlineData("")]
    [InlineData("other")]
    public void PopulatedDatabaseWithoutMarkerOrAdoptIsRejected(string marker)
    {
        var error = Assert.Throws<CliException>(() => Postgres.NeedsAdoption("lab", marker, adopt: false));
        Assert.Contains("--adopt", error.Message);
    }

    [Theory]
    [InlineData("db-init", "postgres", "Unsafe database name")]
    [InlineData("migrate", "template1", "Unsafe database name")]
    [InlineData("db-init", "emsmart_tpl_abc", "reserved for migration templates")]
    [InlineData("db-init", "am21776", "not a valid local scratch name")]
    [InlineData("db-init", "prod-local", "not a valid local scratch name")]
    [InlineData("seed", "am21776", "am21776-local")]
    [InlineData("clean", "lab", "--yes")]
    public async Task GuardFailuresProduceJsonAndNonzeroExit(string command, string db, string expected)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await Program.RunAsync([command, "--db", db, "--json"], stdout, stderr, CancellationToken.None);
        using var json = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(1, exit);
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains(expected, json.RootElement.GetProperty("error").GetString());
        Assert.Empty(stderr.ToString());
    }

    [Theory]
    [InlineData("ems-dev")]
    [InlineData("ems-local")]
    [InlineData("am21776-local")]
    [InlineData("ticket-dev")]
    [InlineData("smoke-test")]
    [InlineData("smoke-tests")]
    public void AcceptsLocalScratchDatabaseNames(string name)
    {
        Assert.Equal(name, Postgres.RequireLocalScratchDatabase(name));
    }

    [Theory]
    [InlineData("am21776")]
    [InlineData("ems-prod-local")]
    [InlineData("stage-dev")]
    [InlineData("preprod-test")]
    public void RejectsNonScratchDatabaseNamesWithHelpfulHint(string name)
    {
        var error = Assert.Throws<CliException>(() => Postgres.RequireLocalScratchDatabase(name));
        Assert.Contains("-local", error.Message);
    }

    [Theory]
    [InlineData("db-drop", new[] { "db-drop", "--yes" }, "explicit --db")]
    [InlineData("db-drop", new[] { "db-drop", "--db", "smoke-local" }, "--yes")]
    [InlineData("db-drop", new[] { "db-drop", "--db", "emsmart-local", "--yes" }, "Refusing to drop default")]
    [InlineData("db-drop", new[] { "db-drop", "--db", "emsmart_tpl_abc", "--yes" }, "migration template")]
    [InlineData("db-drop", new[] { "db-drop", "--db", "am21776", "--yes" }, "not a valid local scratch name")]
    public void DropGuardRejectsUnsafeTargets(string _, string[] args, string expected)
    {
        var options = CliOptions.Parse(args);
        var error = Assert.Throws<CliException>(() => Program.ValidateDropTarget(options));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void DropGuardAcceptsConfirmedScratchDatabase()
    {
        var options = CliOptions.Parse(["db-drop", "--db", "smoke-local", "--yes"]);
        Assert.Equal("smoke-local", Program.ValidateDropTarget(options));
    }
}
