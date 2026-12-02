using System.Data.Common;
using EMSmart.Seeder.Infrastructure;
using EMSmartApi.Application.Common.Interfaces;
using EMSmartApi.Infrastructure.Persistence;
using EMSmartApi.Infrastructure.Persistence.Interceptors;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;
using EMSmartCommon.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace EMSmart.Seeder.IntegrationTests;

/// <summary>
/// Scale tests that instrument EF Core to catch broad command/save regressions in
/// encounter generation. These assert on database command counts and
/// SaveChanges counts (never wall-clock duration) at 10 and 100 encounters.
///
/// A manual 1,000-encounter run is a separate, non-automated exercise - it is
/// intentionally not covered here because container/CI variance makes a fixed
/// threshold at that scale unreliable.
/// </summary>
public sealed class SeederScaleCommandCountTests
{
    private readonly ITestOutputHelper _output;

    public SeederScaleCommandCountTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // Measured on 2026-07-13 after adding bounded Encounter-only batching:
    //   10 encounters  -> 78 commands, 34 SaveChanges calls
    //   100 encounters -> 549 commands, 226 SaveChanges calls
    // The previous 100-encounter baseline was 645 commands / 322 saves. These caps
    // preserve the improvement while leaving modest provider/database variance.
    private const int MaxCommandsAt10 = 95;
    private const int MaxSaveChangesAt10 = 42;
    private const int MaxCommandsAt100 = 600;
    private const int MaxSaveChangesAt100 = 250;

    [Fact]
    public async Task EncounterGeneration_CommandAndSaveChangeCounts_ScaleLinearlyAt10And100Encounters()
    {
        var small = await MeasureEncounterGenerationAsync(encounterCount: 10, fakerSeed: 24601);
        var large = await MeasureEncounterGenerationAsync(encounterCount: 100, fakerSeed: 86420);

        _output.WriteLine($"10 encounters  -> {small.Commands} commands, {small.SaveChanges} SaveChanges calls");
        _output.WriteLine($"100 encounters -> {large.Commands} commands, {large.SaveChanges} SaveChanges calls");

        // Tight measured caps (see baseline above).
        Assert.InRange(small.Commands, 1, MaxCommandsAt10);
        Assert.InRange(small.SaveChanges, 1, MaxSaveChangesAt10);
        Assert.InRange(large.Commands, 1, MaxCommandsAt100);
        Assert.InRange(large.SaveChanges, 1, MaxSaveChangesAt100);

        Assert.True(
            (large.Commands - small.Commands) / 90d < 5.5,
            $"Command slope exceeded 5.5 per added encounter ({(large.Commands - small.Commands) / 90d:F2}); this catches broad per-encounter command regressions.");

        Assert.True(
            (large.SaveChanges - small.SaveChanges) / 90d < 2.4,
            $"SaveChanges slope exceeded 2.4 per added encounter ({(large.SaveChanges - small.SaveChanges) / 90d:F2}); this catches broad per-encounter save regressions.");
    }

    /// <summary>
    /// Spins up a dedicated, freshly migrated database; seeds basic (non-reference-data)
    /// lookup data so the measured phase reflects steady-state encounter generation
    /// rather than one-time setup cost; then runs the real
    /// EncounterOrchestrator.CreateEncounterSet hot path with counting interceptors
    /// attached to a test-owned ApplicationDbContext.
    /// </summary>
    private static async Task<ScaleMeasurement> MeasureEncounterGenerationAsync(int encounterCount, int fakerSeed)
    {
        var container = new PostgreSqlBuilder()
            .WithDatabase("emsmart-seeder-scale-tests")
            .WithUsername("postgres")
            .WithPassword("root123")
            .WithImage("postgres:16.2-bookworm")
            .Build();

        await container.StartAsync();
        try
        {
            var connectionString = container.GetConnectionString();

            var (migrationProvider, migrationContext) = DbContextFactory.Create(connectionString);
            try
            {
                await migrationContext.Database.MigrateAsync();
                if (migrationContext.Database.GetDbConnection() is NpgsqlConnection npgsqlConnection)
                {
                    if (npgsqlConnection.State != System.Data.ConnectionState.Open)
                    {
                        await npgsqlConnection.OpenAsync();
                    }

                    npgsqlConnection.ReloadTypes();
                }
            }
            finally
            {
                await migrationContext.DisposeAsync();
                await migrationProvider.DisposeAsync();
            }

            // BasicDataScenario and EncounterOrchestrator must share one BuilderContext:
            // builders like EncounterBuilder.WithCharges pull from the context's in-memory
            // entity cache (BuilderContext.GetRandom<T>) rather than querying the database,
            // so a fresh cache would not "see" the lookup data seeded a moment ago.
            // The counting interceptors are attached from the start and reset immediately
            // after basic-data setup so only the measured hot path is counted.
            var commandInterceptor = new CountingCommandInterceptor();
            var saveChangesInterceptor = new CountingSaveChangesInterceptor();
            var (measureProvider, measureContext) = CreateInstrumentedContext(connectionString, commandInterceptor, saveChangesInterceptor);
            ScaleMeasurement measurement;
            try
            {
                var builderContext = new BuilderContext(measureContext, seed: fakerSeed);
                await new BasicDataScenario(builderContext).Execute();

                commandInterceptor.Reset();
                saveChangesInterceptor.Reset();

                var orchestrator = new EncounterOrchestrator(builderContext);
                await orchestrator.CreateEncounterSet(encounterCount, EncounterMixStrategy.Realistic);
                measurement = new ScaleMeasurement(commandInterceptor.Count, saveChangesInterceptor.Count);

                // Validate the persisted graph after clearing tracking so batching cannot
                // appear successful merely because entities remain in the local cache.
                measureContext.ChangeTracker.Clear();
                Assert.Equal(encounterCount, await measureContext.Encounters.CountAsync());
                Assert.Equal(encounterCount, await measureContext.Patients.CountAsync());
                Assert.False(await measureContext.Encounters.AnyAsync(encounter =>
                    !measureContext.Patients.Any(patient => patient.Id == encounter.PatientId)
                    || !measureContext.Providers.Any(provider => provider.Id == encounter.ProviderId)));
                Assert.True(await measureContext.EncounterDiagnoses.CountAsync() >= encounterCount);
                Assert.False(await measureContext.EncounterDiagnoses.AnyAsync(diagnosis =>
                    !measureContext.Encounters.Any(encounter => encounter.Id == diagnosis.EncounterId)));
                Assert.True(await measureContext.EncounterTransactions.CountAsync() >= encounterCount);
                Assert.False(await measureContext.EncounterTransactions.AnyAsync(transaction =>
                    transaction.EncounterId == null
                    || !measureContext.Encounters.Any(encounter => encounter.Id == transaction.EncounterId)));
            }
            finally
            {
                await measureContext.DisposeAsync();
                await measureProvider.DisposeAsync();
            }

            return measurement;
        }
        finally
        {
            await container.DisposeAsync();
        }
    }

    /// <summary>
    /// Mirrors <see cref="DbContextFactory.Create"/>'s standalone DI wiring, but additionally
    /// registers the counting interceptors on the DbContextOptionsBuilder so this test can
    /// observe command and SaveChanges activity without modifying production seeder code.
    /// </summary>
    private static (ServiceProvider Provider, ApplicationDbContext Context) CreateInstrumentedContext(
        string connectionString,
        CountingCommandInterceptor commandInterceptor,
        CountingSaveChangesInterceptor saveChangesInterceptor)
    {
        var services = new ServiceCollection();

        var config = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(config)
            .Build();

        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(new SeederHostEnvironment());
        services.AddSingleton<ICurrentIdentityService>(new SeederIdentityService());
        services.AddSingleton<IDateTime>(new SeederDateTimeService());
        services.AddSingleton<IDbConnectionProvider>(new SeederDbConnectionProvider(connectionString));
        services.AddSingleton<AuditableEntitySaveChangesInterceptor>();

        services.AddDbContext<ApplicationDbContext>((sp, options) =>
        {
            var connectionProvider = sp.GetRequiredService<IDbConnectionProvider>();
            options.UseNpgsql(connectionProvider.GetWriterConnectionString(), npgsqlOptions =>
            {
                npgsqlOptions.CommandTimeout(240);
            });

            // Additive to the AuditableEntitySaveChangesInterceptor that
            // ApplicationDbContext.OnConfiguring registers on every context.
            options.AddInterceptors(commandInterceptor, saveChangesInterceptor);
        });

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

        var provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<ApplicationDbContext>();

        return (provider, context);
    }

    private readonly record struct ScaleMeasurement(int Commands, int SaveChanges);

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Interlocked.Increment(ref _count);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CountingSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _count;

        public int Count => _count;

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}