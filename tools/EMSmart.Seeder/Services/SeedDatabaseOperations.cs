using EMSmart.Seeder.Infrastructure;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using EMServices.BillingRules.Application.Services;
using EMServices.BillingRules.Infrastructure;
using EMServices.BillingRules.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EMSmart.Seeder.Services;

internal static class SeedDatabaseOperations
{
    public static async Task CleanAsync(string connectionString, CancellationToken cancellationToken)
    {
        var (provider, context) = DbContextFactory.Create(connectionString);
        await using var _ = provider;
        await using var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);
        await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection, cancellationToken);

        var encounterCount = await context.Encounters.CountAsync(cancellationToken);
        var patientCount = await context.Patients.CountAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE encounter, patient RESTART IDENTITY CASCADE",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        Console.WriteLine($"Deleted {encounterCount} encounter(s), {patientCount} patient(s), and dependent business data. Reference data was kept.");
    }

    public static async Task RebuildAsync(string connectionString, CancellationToken cancellationToken)
    {
        var target = DatabaseGuard.CheckLocalDockerOperation(connectionString);
        var (provider, context) = DbContextFactory.Create(connectionString);
        await using var serviceProvider = provider;
        var billingOptions = new DbContextOptionsBuilder<BillingRulesDbContext>()
            .UseNpgsql(connectionString, options =>
                options.MigrationsHistoryTable("__EFMigrationsHistory", "billing_rules"))
            .Options;
        await using var billingContext = new BillingRulesDbContext(billingOptions);
        if (!context.Database.GetMigrations().Any() || !billingContext.Database.GetMigrations().Any())
        {
            throw SeedMigrations.MigrationRequired("Rebuild cannot recreate the schema because this build contains no migrations.");
        }

        var validationTarget = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(validationTarget.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection, cancellationToken);
        }

        var databaseName = target.Database!;
        var quotedDatabaseName = new NpgsqlCommandBuilder().QuoteIdentifier(databaseName);
        target.Database = "postgres";
        target.Pooling = false;
        await using (var admin = new NpgsqlConnection(target.ConnectionString))
        {
            await admin.OpenAsync(cancellationToken);
            await using (var disableConnections = new NpgsqlCommand(
                $"ALTER DATABASE {quotedDatabaseName} WITH ALLOW_CONNECTIONS false", admin))
            {
                await disableConnections.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var terminateConnections = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminateConnections.Parameters.AddWithValue("database", databaseName);
                await terminateConnections.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var statement in new[]
            {
                $"DROP DATABASE {quotedDatabaseName}",
                $"CREATE DATABASE {quotedDatabaseName}",
                $"ALTER DATABASE {quotedDatabaseName} SET emsmart.seeder_target = 'local-v1'"
            })
            {
                await using var command = new NpgsqlCommand(statement, admin);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        NpgsqlConnection.ClearAllPools();

        Console.WriteLine("Applying E2 migrations...");
        await context.Database.OpenConnectionAsync(cancellationToken);
        await SeedMigrations.EnsureAsync(context, cancellationToken);
        ((NpgsqlConnection)context.Database.GetDbConnection()).ReloadTypes();

        Console.WriteLine("Applying Billing Rules migrations...");
        await SeedMigrations.EnsureAsync(billingContext, cancellationToken);

        Console.WriteLine("Seeding Billing Rules metadata...");
        var ruleSeedingService = new RuleSeedingService(
            new RuleRepository(billingContext),
            new TriggerRepository(billingContext),
            new RuleTriggerRepository(billingContext),
            new ReflectionRuleMetadataSource(),
            NullLogger<RuleSeedingService>.Instance);
        await ruleSeedingService.SeedAllAsync(cancellationToken);

        Console.WriteLine("Seeding the default baseline...");
        var builderContext = new BuilderContext(context, 12345, cancellationToken);
        var runContext = new SeedRunContext(
            builderContext,
            12345,
            "EMS|MC",
            SeedRunMode.Upsert,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?>());
        var runner = new SeedScenarioRunner(new SeedScenarioRegistry(builderContext));
        var report = await runner.RunAsync("billing-rules", runContext, cancellationToken);
        if (!report.Succeeded)
        {
            throw new InvalidOperationException("The database was rebuilt, but default baseline seeding failed.");
        }

        Console.WriteLine("Database rebuilt and default baseline seeded. Restart database-backed Aspire resources before using them.");
    }
}
