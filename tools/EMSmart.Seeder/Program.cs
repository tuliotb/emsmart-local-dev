using System.Text.Json;
using EMSmart.Seeder.Cli;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Specs;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EMSmart.Seeder;

/// <summary>Entry point for the EMSmart local Seeder. <c>e2 seed*</c> and <c>e2 clean</c> call these commands.</summary>
public static class Program
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<int> Main(string[] args)
    {
        // In --json mode stdout carries exactly one JSON document; progress goes to stderr.
        var output = Console.Out;
        var json = args.Contains("--json", StringComparer.Ordinal);
        if (json)
        {
            Console.SetOut(Console.Error);
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            Console.WriteLine("Shutting down...");
            cts.Cancel();
            eventArgs.Cancel = true;
        };
        Console.CancelKeyPress += cancel;
        try
        {
            var parsed = CliParser.Parse(args);
            if (parsed.Outcome == CliParseOutcome.Help)
            {
                CliParser.PrintUsage();
                return 0;
            }
            if (parsed.Outcome == CliParseOutcome.Error)
            {
                return Fail(new SeedError("invalid_command", "parse_cli", null, null, parsed.ErrorMessage!,
                    "Use '--help' to see available commands and options."), json, output);
            }

            var command = parsed.Command!;
            switch (command.Verb)
            {
                case "list":
                    return List(command, output);
                case "schema":
                    var schema = command.Entity is { } entity
                        ? EntitySchema.Describe(entity)
                        : command.Search is { } search
                            ? EntitySchema.Search(search)
                            : SpecValidator.Schema();
                    output.WriteLine(JsonSerializer.Serialize(schema, new JsonSerializerOptions(_jsonOptions) { WriteIndented = !command.Json }));
                    return 0;
                case "schema-index":
                    WriteJson(output, EntitySchema.BuildIndex());
                    return 0;
                case "validate":
                    var (spec, kind) = LoadSpec(command);
                    if (command.Json)
                    {
                        WriteJson(output, new { valid = true, kind, spec.Key });
                    }
                    else
                    {
                        output.WriteLine($"Valid {kind} '{spec.Key}'.");
                    }
                    return 0;
                case "run":
                    return await RunAsync(command, output, cts.Token);
                case "clean":
                    return await CleanAsync(command, cts.Token);
                default:
                    return Fail(new SeedError("invalid_command", "parse_cli", null, null, $"Unknown command: {command.Verb}", null), json, output);
            }
        }
        catch (Exception ex)
        {
            return Fail(SeedError.FromException(ex, "command"), json, output);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            if (json)
            {
                Console.SetOut(output);
            }
        }
    }

    private static int List(CliCommand command, TextWriter output)
    {
        var scenarios = BuiltInScenarios.List().Select(entry => new
        {
            name = entry.Name,
            key = entry.Key,
            description = entry.Description,
            supportedModes = Enum.GetNames<SeedRunMode>()
        }).ToArray();
        if (command.Json)
        {
            WriteJson(output, new { scenarios });
            return 0;
        }

        output.WriteLine("Built-in scenarios:");
        foreach (var scenario in scenarios)
        {
            output.WriteLine($"  {scenario.name,-24} {scenario.description}");
        }
        output.WriteLine();
        output.WriteLine(Environment.GetEnvironmentVariable("EMSEEDER_VIA_E2") == "1"
            ? "Run one with 'e2 seed --scenario <name>'. Write your own with 'e2 seed --spec-file <path>' (see 'e2 seed-schema')."
            : "Run one with 'run --scenario <name>'. Write your own with 'run --spec-file <path>' (see 'schema').");
        return 0;
    }

    private static async Task<int> RunAsync(CliCommand command, TextWriter output, CancellationToken ct)
    {
        var (spec, _) = LoadSpec(command);
        var scenarioName = command.Scenario ?? $"spec-{spec.Key}";

        ConnectionStringWarning.PrintIfSupplied(command.ConnectionString);
        var connectionString = ResolveConnectionString(command.ConnectionString)
            ?? throw new SeedValidationException("connect", null, null, "No connection string provided.",
                "Set EMSEEDER_CONNECTION or use --connection-string.", "connection_required");
        var target = DatabaseGuard.FormatForDisplay(DatabaseGuard.Parse(connectionString));
        if (!command.Json)
        {
            Console.WriteLine($"Target database: {target}");
        }

        var reset = command.Mode == SeedRunMode.ResetScenario;
        if (reset && !DatabaseGuard.ConfirmReset(connectionString, scenarioName, command.Yes))
        {
            if (command.Json)
            {
                WriteJson(output, new
                {
                    succeeded = false,
                    error = new SeedError("cancelled", "confirm_reset", null, null, "Reset was declined.", "Pass --yes to approve the reset.")
                });
            }
            else
            {
                Console.WriteLine("Cancelled.");
            }
            return 2;
        }

        if (!command.Json)
        {
            Console.WriteLine($"Scenario: {scenarioName}  Mode: {command.Mode}  Seed: {command.Seed}");
        }
        var (provider, db) = DbContextFactory.Create(connectionString);
        await using var services = provider;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await DatabaseGuard.ValidateConnectedAsync(connection, ct);
        await SeedMigrations.EnsureAsync(db, ct, apply: !command.DryRun);
        connection.ReloadTypes();

        // The guard and marker checks above cover this connection, so the runner does not repeat them.
        var report = await new SpecRunner(new SeedContext(db, command.Seed, ct), spec) { TargetValidated = true }
            .RunAsync(command.Mode, command.DryRun, allowReset: reset, scenarioName);
        report = report with { TargetDatabase = target };
        if (command.Json)
        {
            WriteJson(output, report);
        }
        else
        {
            ReportWriter.PrintConsoleSummary(report, await ReportWriter.WriteJsonReportAsync(report));
        }
        return report.Succeeded ? 0 : 1;
    }

    private static async Task<int> CleanAsync(CliCommand command, CancellationToken ct)
    {
        ConnectionStringWarning.PrintIfSupplied(command.ConnectionString);
        var connectionString = ResolveConnectionString(command.ConnectionString);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("No connection string provided. Set EMSEEDER_CONNECTION or use --connection-string.");
            return 1;
        }
        try
        {
            DatabaseGuard.CheckLocalDockerOperation(connectionString);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
        if (!DatabaseGuard.ConfirmDatabaseOperation("clean", connectionString, command.Yes))
        {
            Console.WriteLine("Cancelled.");
            return 2;
        }

        var (provider, db) = DbContextFactory.Create(connectionString);
        await using var services = provider;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await DatabaseGuard.ValidateConnectedAsync(connection, ct);
        var (encounters, patients) = await DeleteBusinessDataAsync(db, ct);
        Console.WriteLine($"Deleted {encounters} encounter(s), {patients} patient(s), and dependent business data. Reference data was kept.");
        return 0;
    }

    /// <summary>
    /// Truncates encounters, patients and everything that depends on them. Credit groups are principals of
    /// credit attributes rather than encounter children, so they are truncated explicitly instead of left orphaned.
    /// </summary>
    internal static async Task<(int Encounters, int Patients)> DeleteBusinessDataAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var encounters = await db.Encounters.CountAsync(ct);
        var patients = await db.Patients.CountAsync(ct);
        var tables = string.Join(", ", new[] { typeof(Encounter), typeof(Patient), typeof(EncounterTransactionCreditGroup) }
            .Select(type => db.Model.FindEntityType(type)!)
            .Select(entity => entity.GetSchema() is { } schema ? $"\"{schema}\".\"{entity.GetTableName()}\"" : $"\"{entity.GetTableName()}\""));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync($"TRUNCATE TABLE {tables} RESTART IDENTITY CASCADE", ct);
        await transaction.CommitAsync(ct);
        return (encounters, patients);
    }

    /// <summary>Reads --spec, --spec-file or --scenario and validates it against the EF model without connecting.</summary>
    internal static (SeedSpec Spec, string Kind) LoadSpec(CliCommand command)
    {
        string json;
        try
        {
            json = command.SpecJson ?? File.ReadAllText(command.SpecPath ?? BuiltInScenarios.Resolve(command.Scenario!).Path);
        }
        catch (IOException ex)
        {
            throw SpecValidator.Error("spec-file", ex.Message);
        }

        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        return (SpecValidator.Parse(json, new ModelGraphEngine(new SeedContext(db))), command.Scenario is null ? "spec" : "scenario");
    }

    private static int Fail(SeedError error, bool json, TextWriter output)
    {
        if (json)
        {
            WriteJson(output, new { succeeded = false, error });
        }
        else
        {
            Console.Error.WriteLine($"Error: {error.Message}");
            if (error.Hint is not null)
            {
                Console.Error.WriteLine(error.Hint);
            }
        }
        return 1;
    }

    private static void WriteJson(TextWriter output, object result) => output.WriteLine(JsonSerializer.Serialize(result, _jsonOptions));

    /// <summary>Priority: --connection-string, then EMSEEDER_CONNECTION, then appsettings.Development.json over appsettings.json.</summary>
    private static string? ResolveConnectionString(string? fromCli)
    {
        if (!string.IsNullOrWhiteSpace(fromCli))
        {
            return fromCli;
        }
        if (Environment.GetEnvironmentVariable("EMSEEDER_CONNECTION") is { Length: > 0 } fromEnvironment)
        {
            return fromEnvironment;
        }
        var config = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .Build();
        return config.GetConnectionString("DefaultConnection") is { Length: > 0 } fromSettings ? fromSettings : null;
    }
}

internal static class ConnectionStringWarning
{
    internal static void PrintIfSupplied(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Warning: command-line connection strings may be exposed in process metadata or shell history. Prefer EMSEEDER_CONNECTION.");
        }
    }
}
