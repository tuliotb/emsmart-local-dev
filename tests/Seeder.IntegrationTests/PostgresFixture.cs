using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Specs;
using EMSmartApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EMSmart.Seeder.IntegrationTests;

[CollectionDefinition("Postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;

/// <summary>One migrated Postgres with the local-v1 marker, shared by the database tests.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithDatabase("emsmart-seeder-tests").WithUsername("postgres").WithPassword("root123")
        .WithImage("postgres:16.2-bookworm").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var (provider, db) = DbContextFactory.Create(ConnectionString);
        await using var services = provider;
        await db.Database.MigrateAsync();
        await SetMarkerAsync("local-v1");
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        connection.ReloadTypes();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task<SeedRunReport> RunAsync(string specJson, SeedRunMode mode = SeedRunMode.Upsert, bool dryRun = false) =>
        await RunAsync(SpecValidator.Parse(specJson), mode, dryRun);

    public async Task<SeedRunReport> RunAsync(SeedSpec spec, SeedRunMode mode = SeedRunMode.Upsert, bool dryRun = false)
    {
        var (provider, db) = DbContextFactory.Create(ConnectionString);
        await using var services = provider;
        var report = await new SpecRunner(new SeedContext(db), spec).RunAsync(mode, dryRun, allowReset: mode == SeedRunMode.ResetScenario);
        if (!report.Succeeded)
        {
            Console.Error.WriteLine($"Seed run '{spec.Key}' failed: {report.Error}");
        }
        return report;
    }

    public async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        var (provider, db) = DbContextFactory.Create(ConnectionString);
        await using var services = provider;
        return await query(db);
    }

    public async Task SetMarkerAsync(string? value)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        var sql = value is null
            ? $"ALTER DATABASE \"{connection.Database}\" RESET emsmart.seeder_target"
            : $"ALTER DATABASE \"{connection.Database}\" SET emsmart.seeder_target = '{value}'";
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
        // Database settings apply when a session starts, so pooled sessions must not keep the old marker.
        NpgsqlConnection.ClearAllPools();
    }
}
