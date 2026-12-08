namespace EMSmart.Seeder.IntegrationTests;

[Collection("Console global")]
public class DatabaseGuardTests
{
    [Theory]
    [InlineData("Host=localhost;Database=ems-dev;Username=postgres;Password=root123", "localhost")]
    [InlineData("Host=127.0.0.1;Database=ems-dev;Username=postgres;Password=root123", "127.0.0.1")]
    [InlineData("Host=host.docker.internal;Database=ems-dev;Username=postgres;Password=root123", "host.docker.internal")]
    [InlineData("Host=postgres.local;Database=ems-dev;Username=postgres;Password=root123", "postgres.local")]
    public void Check_AllowsLocalHosts(string connectionString, string expectedHost)
    {
        var host = DatabaseGuard.Check(connectionString);

        Assert.Equal(expectedHost, host);
    }

    [Theory]
    [InlineData("prod.example.com")]
    [InlineData("prod.local")]
    public void Check_RejectsNonLocalHost(string hostName)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DatabaseGuard.Check($"Host={hostName};Database=ems;Username=postgres;Password=root123"));

        Assert.Contains("Database guard rejected", ex.Message);
    }

    [Theory]
    [InlineData("Host=localhost,postgres;Database=ems-dev")]
    [InlineData("Host=10.0.0.2;Database=ems-dev")]
    [InlineData("Host=example.com;Database=ems-dev")]
    [InlineData("Host=localhost;Database=ems-production")]
    [InlineData("Host=localhost;Database=ems-stage")]
    [InlineData("Host=localhost;Database=ems")]
    [InlineData("Host=;Database=ems-dev")]
    [InlineData("Host=localhost;Database=")]
    [InlineData("not a connection string")]
    public void Check_RejectsUnsafeOrInvalidTargets(string connectionString)
    {
        Assert.Throws<InvalidOperationException>(() => DatabaseGuard.Check(connectionString));
    }

    [Fact]
    public void FormatForDisplay_HidesPassword()
    {
        var display = DatabaseGuard.FormatForDisplay("Host=localhost;Database=ems-dev;Username=postgres;Password=secret");

        Assert.Contains("Host=localhost", display);
        Assert.Contains("Database=ems-dev", display);
        Assert.DoesNotContain("secret", display);
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=5433;Database=emsmart-local;Username=postgres;Password=root123")]
    [InlineData("Host=LOCALHOST;Port=5433;Database=emsmart-local;Username=postgres;Password=root123")]
    public void CheckLocalDockerOperation_AllowsLoopbackPort5433(string connectionString)
    {
        var target = DatabaseGuard.CheckLocalDockerOperation(connectionString);

        Assert.Equal(5433, target.Port);
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=5432;Database=emsmart-local")]
    [InlineData("Host=host.docker.internal;Port=5433;Database=emsmart-local")]
    public void CheckLocalDockerOperation_RejectsOtherTargets(string connectionString)
    {
        Assert.Throws<InvalidOperationException>(() => DatabaseGuard.CheckLocalDockerOperation(connectionString));
    }

    [Fact]
    public void ConfirmReset_ReturnsTrueWhenYesFlagIsSet()
    {
        Assert.True(DatabaseGuard.ConfirmReset("Host=localhost;Database=ems-dev", "dev-default", yesFlag: true));
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("y", true)]
    [InlineData("no", false)]
    [InlineData("", false)]
    public void ConfirmReset_UsesConsoleInputWhenYesFlagIsNotSet(string input, bool expected)
    {
        var originalIn = Console.In;
        var originalOut = Console.Out;
        try
        {
            Console.SetIn(new StringReader(input));
            Console.SetOut(new StringWriter());
            Assert.Equal(expected, DatabaseGuard.ConfirmReset("Host=localhost;Database=ems-dev", "dev-default", yesFlag: false));
        }
        finally
        {
            Console.SetIn(originalIn);
            Console.SetOut(originalOut);
        }
    }
}
