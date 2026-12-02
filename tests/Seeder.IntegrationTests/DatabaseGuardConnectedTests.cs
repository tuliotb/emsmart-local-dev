using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class DatabaseGuardConnectedTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithDatabase("emsmart-agent-lab-local").WithUsername("postgres").WithPassword("root123")
        .WithImage("postgres:16.2-bookworm").Build();

    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task ConnectedGuard_RejectsMissingMarker()
    {
        await SetMarkerAsync(null);
        await using var connection = await OpenFreshAsync();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedTargetDatabaseGuard.ValidateConnectedAsync(connection));
        Assert.Contains("emsmart.seeder_target=local-v1", exception.Message);
        Assert.DoesNotContain("root123", exception.Message);
    }

    [Fact]
    public async Task ConnectedGuard_RejectsSessionOptionsSpoofWithoutDatabaseMarker()
    {
        await SetMarkerAsync(null);
        var builder = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Pooling = false, Options = "-c emsmart.seeder_target=local-v1" };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SeedTargetDatabaseGuard.ValidateConnectedAsync(connection));
    }

    [Fact]
    public async Task ConnectedGuard_RejectsRoleLevelMarkerWithoutDatabaseMarker()
    {
        await SetMarkerAsync(null);
        await using var setup = await OpenFreshAsync();
        var role = QuoteIdentifier(setup.UserName ?? throw new InvalidOperationException("Test connection did not provide a user name."));
        try
        {
            await using var set = new NpgsqlCommand($"ALTER ROLE {role} SET emsmart.seeder_target = 'local-v1'", setup);
            await set.ExecuteNonQueryAsync();
            await using var connection = await OpenFreshAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => SeedTargetDatabaseGuard.ValidateConnectedAsync(connection));
        }
        finally
        {
            await using var admin = await OpenFreshAsync();
            await using var reset = new NpgsqlCommand($"ALTER ROLE {role} RESET emsmart.seeder_target", admin);
            await reset.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task ConnectedGuard_RejectsWrongMarker()
    {
        await SetMarkerAsync("wrong");
        await using var connection = await OpenFreshAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SeedTargetDatabaseGuard.ValidateConnectedAsync(connection));
    }

    [Fact]
    public async Task ConnectedGuard_AcceptsExactMarker()
    {
        await SetMarkerAsync("local-v1");
        await using var connection = await OpenFreshAsync();
        await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection);
    }

    private async Task SetMarkerAsync(string? value)
    {
        await using var connection = await OpenFreshAsync();
        var database = QuoteIdentifier(connection.Database);
        var sql = value is null
            ? $"ALTER DATABASE {database} RESET emsmart.seeder_target"
            : $"ALTER DATABASE {database} SET emsmart.seeder_target = '{value.Replace("'", "''", StringComparison.Ordinal)}'";
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<NpgsqlConnection> OpenFreshAsync()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Pooling = false }.ConnectionString;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}