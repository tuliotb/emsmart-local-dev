using EMSmart.Seeder.Infrastructure;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SeedScenarioRunnerTransactionTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithDatabase("runner-transactions-tests").WithUsername("postgres").WithPassword("root123")
        .WithImage("postgres:16.2-bookworm").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var (provider, context) = DbContextFactory.Create(_container.GetConnectionString());
        try
        {
            await context.Database.MigrateAsync();
            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using (var marker = new NpgsqlCommand($"ALTER DATABASE \"{connection.Database}\" SET emsmart.seeder_target = 'local-v1'", connection))
            {
                await marker.ExecuteNonQueryAsync();
            }
            connection.ReloadTypes();
        }
        finally { await context.DisposeAsync(); await provider.DisposeAsync(); }
    }
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task Programmatic_run_rejects_database_without_marker_before_scenario_executes()
    {
        await using (var connection = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var reset = new NpgsqlCommand($"ALTER DATABASE \"{connection.Database}\" RESET emsmart.seeder_target", connection);
            await reset.ExecuteNonQueryAsync();
        }

        var invoked = false;
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success, () => invoked = true));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync("test", fixture.RunContext));

        Assert.Contains("required DATABASE-scope marker", exception.Message);
        Assert.False(invoked);
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Direct_scenario_invocation_inside_caller_transaction_is_rejected()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success));
        var registry = new SeedScenarioRegistry(fixture.RunContext.BuilderContext);
        var scenario = registry.Get("basic") ?? throw new InvalidOperationException("Basic scenario was not registered.");
        await using var transaction = await fixture.BeginTransactionAsync();
        var directContext = new SeedRunContext(
            fixture.RunContext.BuilderContext,
            1,
            "test",
            SeedRunMode.Append,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => scenario.RunAsync(directContext));

        Assert.Contains("must be executed through SeedScenarioRunner", exception.Message);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Reset_requires_explicit_programmatic_approval()
    {
        var invoked = false;
        var scenario = new TestScenario("test", ScenarioOutcome.Success, () => invoked = true, new[] { "ResetScenario" });
        await using var fixture = CreateFixture(scenario);
        var rejectedContext = new SeedRunContext(
            fixture.RunContext.BuilderContext,
            1,
            "test",
            SeedRunMode.ResetScenario,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync("test", rejectedContext));

        Assert.Contains("explicit destructive-operation approval", exception.Message);
        Assert.False(invoked);

        var approvedContext = new SeedRunContext(
            fixture.RunContext.BuilderContext,
            1,
            "test",
            SeedRunMode.ResetScenario,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?>(),
            allowDestructiveOperations: true);
        var report = await fixture.Runner.RunAsync("test", approvedContext);
        Assert.True(report.Succeeded);
        Assert.True(invoked);
    }

    [Fact]
    public async Task Programmatic_run_validates_parameters_before_scenario_invocation()
    {
        var invoked = false;
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success, () => invoked = true));
        var invalidContext = new SeedRunContext(
            fixture.RunContext.BuilderContext,
            1,
            "test",
            SeedRunMode.Append,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?> { ["unknown"] = 1 });

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => fixture.Runner.RunAsync("test", invalidContext));

        Assert.Contains("does not support parameter", exception.Message);
        Assert.False(invoked);
    }

    [Fact]
    public async Task Registered_scenario_parameter_limits_are_enforced_by_runner()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success));
        var registry = new SeedScenarioRegistry(fixture.RunContext.BuilderContext);
        var runner = new SeedScenarioRunner(registry);
        var invalidContext = new SeedRunContext(
            fixture.RunContext.BuilderContext,
            1,
            "test",
            SeedRunMode.Upsert,
            Guid.NewGuid().ToString("N"),
            new Dictionary<string, object?> { ["encounterCount"] = 1001 });

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync("realistic-population", invalidContext));

        Assert.Contains("cannot exceed 1000", exception.Message);
    }

    [Fact]
    public async Task Successful_report_commits()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success));
        var report = await fixture.Runner.RunAsync("test", fixture.RunContext);
        Assert.True(report.Succeeded);
        Assert.Equal(1, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Failed_report_rolls_back_and_clears_committed_results()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.FailedReport));
        var report = await fixture.Runner.RunAsync("test", fixture.RunContext);
        Assert.True(report.RolledBack);
        Assert.Empty(report.EntityCounts);
        Assert.Empty(report.GeneratedKeys);
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Exception_rolls_back()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Exception));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync("test", fixture.RunContext));
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Failed_report_and_rollback_failure_preserve_both_diagnostics()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.FailedReportClosedConnection));
        var exception = await Assert.ThrowsAsync<AggregateException>(() => fixture.Runner.RunAsync("test", fixture.RunContext));
        Assert.Contains(exception.InnerExceptions, inner => inner.Message.Contains("test failure"));
        Assert.Contains(exception.InnerExceptions, inner => !inner.Message.Contains("test failure"));
    }

    [Fact]
    public async Task Baseline_stops_after_first_failed_report()
    {
        var billingInvoked = false;
        await using var fixture = CreateFixture(
            new TestScenario("basic", ScenarioOutcome.FailedReport),
            new TestScenario("realistic-population", ScenarioOutcome.Success, () => billingInvoked = true));
        var reports = await fixture.Runner.RunDefaultBaselineAsync(fixture.RunContext);
        Assert.Single(reports);
        Assert.False(billingInvoked);
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Pre_cancelled_run_writes_nothing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var fixture = CreateFixture(cancellation.Token, new TestScenario("test", ScenarioOutcome.Success));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Runner.RunAsync("test", fixture.RunContext, cancellation.Token));

        Assert.Equal(0, await fixture.RowCountAsync());
        Assert.Empty(fixture.RunContext.BuilderContext.GetCreatedCounts());
    }

    [Fact]
    public async Task Cancellation_after_write_rolls_back_and_resets_context()
    {
        using var cancellation = new CancellationTokenSource();
        await using var fixture = CreateFixture(cancellation.Token, new TestScenario("test", ScenarioOutcome.Success, cancellation.Cancel));
        fixture.RunContext.Warnings.Add("stale");
        fixture.RunContext.MarkReferenceDataImported();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Runner.RunAsync("test", fixture.RunContext, cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, await fixture.RowCountAsync());
        Assert.Empty(fixture.RunContext.Warnings);
        Assert.False(fixture.RunContext.HasReferenceData);
        Assert.Empty(fixture.RunContext.BuilderContext.GetCreatedCounts());
    }

    [Fact]
    public async Task Cancellation_after_modeled_builder_save_rolls_back_model_and_cache()
    {
        using var cancellation = new CancellationTokenSource();
        await using var fixture = CreateFixture(cancellation.Token, new TestScenario("test", ScenarioOutcome.BuilderThenCancel, cancellation.Cancel));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Runner.RunAsync("test", fixture.RunContext, cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(0, await fixture.PatientCountAsync());
        Assert.Empty(fixture.RunContext.BuilderContext.GetCreatedCounts());
        Assert.Empty(((DbContext)fixture.RunContext.BuilderContext.DbContext).ChangeTracker.Entries());
    }

    [Fact]
    public async Task Reset_style_failure_restores_original_rows()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.ResetFailure));
        await fixture.SetRowsAsync(7);
        var report = await fixture.Runner.RunAsync("test", fixture.RunContext);
        Assert.True(report.RolledBack);
        Assert.Equal(new[] { 7 }, await fixture.ValuesAsync());
    }

    [Fact]
    public async Task Same_context_can_be_reused_after_rollback_without_stale_state()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.FailOnce));
        Assert.True((await fixture.Runner.RunAsync("test", fixture.RunContext)).RolledBack);
        var second = await fixture.Runner.RunAsync("test", fixture.RunContext);
        Assert.True(second.Succeeded);
        Assert.Equal(1, second.EntityCounts["Probe"]);
        Assert.Equal(new[] { "Probe.Name=test" }, second.GeneratedKeys);
        Assert.Equal(1, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Existing_transaction_is_rejected_and_remains_usable()
    {
        await using var fixture = CreateFixture(new TestScenario("test", ScenarioOutcome.Success));
        await using var outer = await fixture.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync("test", fixture.RunContext));
        await fixture.InsertAsync(9);
        await outer.CommitAsync();
        Assert.Equal(new[] { 9 }, await fixture.ValuesAsync());
    }

    [Fact]
    public async Task Second_baseline_failure_preserves_first_commit()
    {
        await using var fixture = CreateFixture(new TestScenario("basic", ScenarioOutcome.Success), new TestScenario("realistic-population", ScenarioOutcome.FailedReport));
        var reports = await fixture.Runner.RunDefaultBaselineAsync(fixture.RunContext);
        Assert.Equal(2, reports.Count);
        Assert.True(reports[0].Succeeded);
        Assert.True(reports[1].RolledBack);
        Assert.Equal(1, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Mismatched_runner_token_is_rejected_before_writing()
    {
        using var runCancellation = new CancellationTokenSource();
        using var suppliedCancellation = new CancellationTokenSource();
        await using var fixture = CreateFixture(runCancellation.Token, new TestScenario("test", ScenarioOutcome.Success));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Runner.RunAsync("test", fixture.RunContext, suppliedCancellation.Token));
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Mismatched_registry_context_is_rejected_before_writing()
    {
        using var cancellation = new CancellationTokenSource();
        await using var fixture = CreateFixture(cancellation.Token, new TestScenario("test", ScenarioOutcome.Success));
        var otherContext = new BuilderContext(fixture.RunContext.BuilderContext.DbContext, 1, cancellation.Token);
        var runner = new SeedScenarioRunner(new SeedScenarioRegistry(otherContext), _ => new TestScenario("test", ScenarioOutcome.Success));

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync("test", fixture.RunContext, cancellation.Token));
        Assert.Equal(0, await fixture.RowCountAsync());
    }

    [Fact]
    public async Task Baseline_reports_counts_and_keys_per_scenario()
    {
        await using var fixture = CreateFixture(new TestScenario("basic", ScenarioOutcome.Success), new TestScenario("realistic-population", ScenarioOutcome.Success));
        var reports = await fixture.Runner.RunDefaultBaselineAsync(fixture.RunContext);
        Assert.All(reports, report => Assert.Equal(1, report.EntityCounts["Probe"]));
        Assert.Equal(new[] { "Probe.Name=basic" }, reports[0].GeneratedKeys);
        Assert.Equal(new[] { "Probe.Name=realistic-population" }, reports[1].GeneratedKeys);
    }

    private RunnerFixture CreateFixture(params ISeedScenario[] scenarios) => new(_container.GetConnectionString(), CancellationToken.None, scenarios);
    private RunnerFixture CreateFixture(CancellationToken cancellationToken, params ISeedScenario[] scenarios) => new(_container.GetConnectionString(), cancellationToken, scenarios);

    private enum ScenarioOutcome { Success, FailedReport, Exception, ResetFailure, FailOnce, FailedReportClosedConnection, BuilderThenCancel }
    private sealed record Probe(string Name);

    private sealed class TestScenario(
        string name,
        ScenarioOutcome outcome,
        Action? invoked = null,
        IReadOnlyList<string>? supportedModes = null) : ISeedScenario
    {
        private int _runs;
        public string Name => name;
        public string Description => "Transaction test scenario";
        public IReadOnlyList<SeedParameterDefinition> Parameters => Array.Empty<SeedParameterDefinition>();
        public IReadOnlyList<string> SupportedModes => supportedModes ?? new[] { "Append" };
        public bool CanCleanup => false;
        public Task CleanupAsync(SeedRunContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<SeedRunReport> RunAsync(SeedRunContext context, CancellationToken cancellationToken = default)
        {
            _runs++;
            var db = (DbContext)context.BuilderContext.DbContext;
            if (outcome == ScenarioOutcome.BuilderThenCancel)
            {
                await new PatientBuilder(context.BuilderContext).Build();
                invoked?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (outcome == ScenarioOutcome.ResetFailure)
            {
                await db.Database.ExecuteSqlRawAsync("DELETE FROM runner_transaction_probe", cancellationToken);
            }
            await db.Database.ExecuteSqlRawAsync("INSERT INTO runner_transaction_probe(value) VALUES (1)", cancellationToken);
            if (outcome == ScenarioOutcome.Exception)
            {
                throw new InvalidOperationException("test failure");
            }

            context.BuilderContext.Register(new Probe(name));
            invoked?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (outcome == ScenarioOutcome.FailedReportClosedConnection)
            {
                await db.Database.CloseConnectionAsync();
            }
            return new SeedRunReport
            {
                ScenarioName = name,
                Mode = "Append",
                FakerSeed = 1,
                Tenant = "test",
                TargetDatabase = "postgres",
                StartedAt = DateTime.UtcNow,
                CompletedAt = DateTime.UtcNow,
                Succeeded = outcome == ScenarioOutcome.Success || outcome == ScenarioOutcome.FailOnce && _runs > 1,
                ErrorMessage = outcome is ScenarioOutcome.FailedReport or ScenarioOutcome.ResetFailure or ScenarioOutcome.FailedReportClosedConnection || outcome == ScenarioOutcome.FailOnce && _runs == 1 ? "test failure" : null,
                EntityCounts = new() { ["Probe"] = 1 },
                GeneratedKeys = new() { "probe=1" }
            };
        }
    }

    private sealed class RunnerFixture : IAsyncDisposable
    {
        private readonly IAsyncDisposable _provider;
        private readonly DbContext _db;
        public SeedScenarioRunner Runner { get; }
        public SeedRunContext RunContext { get; }

        public RunnerFixture(string connectionString, CancellationToken cancellationToken, IReadOnlyList<ISeedScenario> scenarios)
        {
            var (provider, context) = DbContextFactory.Create(connectionString);
            _provider = provider;
            _db = context;
            context.Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS runner_transaction_probe(value integer NOT NULL); TRUNCATE runner_transaction_probe");
            var builderContext = new BuilderContext(context, 1, cancellationToken);
            RunContext = new SeedRunContext(builderContext, 1, "test", SeedRunMode.Append, Guid.NewGuid().ToString("N"), new Dictionary<string, object?>());
            Runner = new SeedScenarioRunner(new SeedScenarioRegistry(builderContext), name => scenarios.FirstOrDefault(s => s.Name == name));
        }

        public async Task<int> RowCountAsync()
        {
            var connection = (NpgsqlConnection)_db.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            await using var command = new NpgsqlCommand("SELECT COUNT(*)::int FROM runner_transaction_probe", connection);
            return (int)(await command.ExecuteScalarAsync())!;
        }
        public Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync() => _db.Database.BeginTransactionAsync();
        public Task<int> PatientCountAsync() => _db.Set<Patient>().CountAsync();
        public Task InsertAsync(int value) => _db.Database.ExecuteSqlRawAsync("INSERT INTO runner_transaction_probe(value) VALUES ({0})", value);
        public async Task SetRowsAsync(int value) { await _db.Database.ExecuteSqlRawAsync("TRUNCATE runner_transaction_probe"); await InsertAsync(value); }
        public async Task<int[]> ValuesAsync()
        {
            var connection = (NpgsqlConnection)_db.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            await using var command = new NpgsqlCommand("SELECT value FROM runner_transaction_probe ORDER BY value", connection);
            await using var reader = await command.ExecuteReaderAsync();
            var values = new List<int>(); while (await reader.ReadAsync())
            {
                values.Add(reader.GetInt32(0));
            }

            return values.ToArray();
        }
        public async ValueTask DisposeAsync() { await _db.DisposeAsync(); await _provider.DisposeAsync(); }
    }
}