using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class SqlCommandTests
{
    [Fact]
    public void UsesAReadOnlySessionAndTransactionWithOneSqlArgument()
    {
        var (statement, json) = SqlCommand.PrepareQuery("SELECT id FROM encounter;", 7);
        Assert.True(json);
        Assert.Contains("SELECT id FROM encounter", statement);
        Assert.DoesNotContain("encounter;", statement);
        Assert.Contains("LIMIT 8", statement);
        var arguments = SqlCommand.BuildArguments("agent-lab-local", statement, json);
        Assert.Equal(new[]
        {
            "docker", "exec", "-i", Postgres.Container, "psql", "-X", "-q", "-w", "-U", "postgres",
            "-d", "agent-lab-local", "-v", "ON_ERROR_STOP=1", "-At",
            "-c", "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;",
            "-c", "SET standard_conforming_strings = on; SET SESSION AUTHORIZATION pg_read_all_data;",
            "-c", "BEGIN READ ONLY; SET LOCAL statement_timeout = '30s';",
            "-c", statement, "-c", "ROLLBACK;"
        }, arguments);
    }

    [Theory]
    [InlineData("SELECT 'a;''b' AS \"semi;colon\"")]
    [InlineData("SELECT $$a;b$$, $tag$c;d$tag$")]
    [InlineData("SELECT E'a\\';b'")]
    [InlineData("SELECT E'a' -- continuation\n ';b\\'c'")]
    [InlineData("/* a; /* b; */ c; */ WITH q AS (SELECT 1) SELECT * FROM q")]
    [InlineData("SELECT 1 -- comment;")]
    [InlineData("VALUES (1), (2)")]
    [InlineData("TABLE encounter")]
    public void AcceptsQuotedSemicolonsCommentsAndResultQueries(string sql)
    {
        var (statement, json) = SqlCommand.PrepareQuery(sql + "\n; -- trailing ; comment", 50);
        Assert.True(json);
        Assert.Contains(sql, statement);
        Assert.Contains("LIMIT 51", statement);
        Assert.DoesNotContain("trailing", statement);
    }

    [Theory]
    [InlineData("SELECT 1; SELECT 2;")]
    [InlineData("SELECT 1;;")]
    [InlineData("SELECT 1; -- comment\nSELECT 2")]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT $tag$unterminated")]
    [InlineData("SELECT 1 /* unterminated")]
    [InlineData("SELECT 1; /* unterminated")]
    [InlineData("\\i other.sql")]
    [InlineData("SELECT 1\n\\g")]
    [InlineData("SET TRANSACTION READ WRITE")]
    [InlineData("   -- only a comment")]
    public void RejectsMultipleStatementsClientCommandsAndMalformedSql(string query)
    {
        Assert.Throws<CliException>(() => SqlCommand.PrepareQuery(query, 50));
    }

    [Theory]
    [InlineData("SHOW transaction_read_only")]
    [InlineData("EXPLAIN SELECT * FROM encounter")]
    [InlineData("DELETE FROM encounter")]
    public void UsesPsqlRowsForCommandsOutsideTheSelectWrapper(string query)
    {
        var (statement, json) = SqlCommand.PrepareQuery(query, 50);
        Assert.False(json);
        var arguments = SqlCommand.BuildArguments("agent-lab-local", statement, json);
        Assert.Contains("--csv", arguments);
        Assert.Contains("BEGIN READ ONLY; SET LOCAL statement_timeout = '30s';", arguments);
        Assert.EndsWith(query, statement);
    }

    [Theory]
    [InlineData("sql", "--query", "SELECT 1")]
    [InlineData("sql", "--db", "postgres", "--query", "SELECT 1")]
    [InlineData("sql", "--db", "agent-lab-local")]
    [InlineData("sql", "--db", "agent-lab-local", "--query", "SELECT 1", "--file", "test.sql")]
    public async Task ValidatesDatabaseAndQuerySourceBeforeCallingDocker(params string[] args)
    {
        using var stdout = new StringWriter();
        var exitCode = await Program.RunAsync([.. args, "--json"], stdout, TextWriter.Null, CancellationToken.None);
        Assert.Equal(1, exitCode);
        Assert.Contains("\"ok\": false", stdout.ToString());
        Assert.DoesNotContain("docker", stdout.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("null")]
    [InlineData("[]")]
    public void ParseJsonRowsReturnsEmptyArrayForEmptyOrNullOutput(string raw)
    {
        var rows = SqlCommand.ParseJsonRows(raw);
        Assert.NotNull(rows);
        Assert.Empty(rows);
    }
}
