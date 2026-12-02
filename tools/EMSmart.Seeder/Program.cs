using System.Diagnostics;
using System.Text.Json;
using EMSmart.Seeder.Cli;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Models;
using EMSmart.Seeder.Recipes;
using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Scenarios;
using EMSmart.Seeder.Services;
using EMSmart.Seeder.Specs;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace EMSmart.Seeder;

/// <summary>
/// Entry point for the EMSmart Local Seeder console application.
/// Supports list, describe, and run commands over the shared scenario API.
/// </summary>
public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<int> Main(string[] args)
    {
        var output = Console.Out;
        var jsonRequested = args.Contains("--json", StringComparer.Ordinal);
        if (jsonRequested)
        {
            Console.SetOut(Console.Error);
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            Console.WriteLine("Shutting down...");
            cts.Cancel();
            eventArgs.Cancel = true;
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            var parseResult = CliParser.Parse(args);
            if (parseResult.Outcome == CliParseOutcome.Help)
            {
                CliParser.PrintUsage();
                return 0;
            }
            if (parseResult.Outcome == CliParseOutcome.Error)
            {
                return Fail(new SeedError("invalid_command", "parse_cli", null, null, parseResult.ErrorMessage!,
                    "Use '--help' to see available commands and options."), jsonRequested, output);
            }

            var command = parseResult.Command!;
            var catalog = new ScenarioCatalog();

            switch (command.Verb)
            {
                case "list":
                    if (command.Json)
                    {
                        WriteJson(output, new { scenarios = catalog.List() });
                        return 0;
                    }
                    return await HandleList(catalog);

                case "schema":
                    var schema = command.Entity is { } entity ? EntitySchema.Describe(entity) : SpecValidator.Schema();
                    output.WriteLine(JsonSerializer.Serialize(schema,
                        new JsonSerializerOptions(JsonOptions) { WriteIndented = !command.Json }));
                    return 0;

                case "schema-index":
                    WriteJson(output, EntitySchema.BuildIndex());
                    return 0;

                case "validate":
                    return HandleValidate(command, catalog, output);

                case "describe":
                    return await HandleDescribe(catalog, command.ScenarioName!);

                case "run":
                    return await HandleRun(command, catalog, output, cts.Token);

                case "clean":
                case "rebuild":
                    return await HandleDatabaseOperation(command, cts.Token);

                case "ui":
                    using (var webHost = new WebHost(command.UiPort ?? 5111, catalog))
                    {
                        await webHost.StartAsync(cts.Token);
                    }
                    return 0;

                default:
                    Console.Error.WriteLine($"Unknown command: {command.Verb}");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            return Fail(SeedError.FromException(ex, "command"), jsonRequested, output);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            if (jsonRequested)
            {
                Console.SetOut(output);
            }
        }
    }

    private static async Task<int> HandleDatabaseOperation(CliCommand command, CancellationToken cancellationToken)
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
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        if (!DatabaseGuard.ConfirmDatabaseOperation(command.Verb, connectionString, command.YesFlag))
        {
            Console.WriteLine("Cancelled.");
            return 2;
        }

        if (command.Verb == "clean")
        {
            await SeedDatabaseOperations.CleanAsync(connectionString, cancellationToken);
        }
        else
        {
            await SeedDatabaseOperations.RebuildAsync(connectionString, cancellationToken);
        }
        return 0;
    }

    private static Task<int> HandleList(ScenarioCatalog catalog)
    {
        var scenarios = catalog.List();
        Console.WriteLine("Available scenarios:");
        Console.WriteLine(new string('-', 60));
        Console.WriteLine($"{"Name",-35} Description");
        Console.WriteLine(new string('-', 60));

        foreach (var s in scenarios)
        {
            Console.WriteLine($"{s.Name,-35} {s.Description}");
        }

        Console.WriteLine();
        Console.WriteLine("Use 'describe <scenario>' for details and parameters.");
        Console.WriteLine("Use 'run --scenario <name>' to execute a scenario.");
        return Task.FromResult(0);
    }

    private static Task<int> HandleDescribe(ScenarioCatalog catalog, string name)
    {
        var descriptor = catalog.Describe(name);
        if (descriptor == null)
        {
            Console.Error.WriteLine($"Unknown scenario: '{name}'.");
            Console.Error.WriteLine("Use 'list' to see available scenarios.");
            return Task.FromResult(1);
        }

        Console.WriteLine($"Scenario: {descriptor.Name}");
        Console.WriteLine($"Description: {descriptor.Description}");
        Console.WriteLine($"Supported modes: {string.Join(", ", descriptor.SupportedModes)}");
        Console.WriteLine();

        if (descriptor.Parameters.Count > 0)
        {
            Console.WriteLine("Parameters:");
            Console.WriteLine(new string('-', 80));
            Console.WriteLine($"{"Name",-25} {"Type",-15} {"Required",-10} {"Default",-20} Description");
            Console.WriteLine(new string('-', 80));

            foreach (var p in descriptor.Parameters)
            {
                var required = p.Required ? "Yes" : "No";
                var defaultVal = p.DefaultValue?.ToString() ?? "(none)";
                Console.WriteLine($"{p.Name,-25} {p.Type,-15} {required,-10} {defaultVal,-20} {p.Description}");
            }
        }
        else
        {
            Console.WriteLine("This scenario has no configurable parameters.");
        }

        return Task.FromResult(0);
    }

    private static int HandleValidate(CliCommand command, ScenarioCatalog catalog, TextWriter output)
    {
        if (command.RecipePath is { } path)
        {
            var recipe = LoadRecipe(path);
            var request = new SeedRunRequest(string.Empty, path, "EMS|MC", 12345, SeedRunMode.Upsert,
                new Dictionary<string, object?>(), string.Empty);
            var valid = ValidateRunRequest(catalog, RecipeMerger.Merge(recipe, request));
            if (command.Json)
            {
                WriteJson(output, new { valid = true, kind = "recipe", scenario = valid.Scenario });
            }
            else
            {
                output.WriteLine($"Valid recipe for scenario '{valid.Scenario}'.");
            }
        }
        else
        {
            var spec = LoadSpec(command);
            if (command.Json)
            {
                WriteJson(output, new { valid = true, kind = "spec", spec.Key });
            }
            else
            {
                output.WriteLine($"Valid spec '{spec.Key}'.");
            }
        }
        return 0;
    }

    private static async Task<int> HandleRun(CliCommand command, ScenarioCatalog catalog, TextWriter output, CancellationToken ct)
    {
        var request = command.RunRequest!;
        SeedRecipe? recipe = null;
        SeedSpec? spec = null;
        if (command.RecipePath is { } path)
        {
            recipe = LoadRecipe(path);
            request = RecipeMerger.Merge(recipe, request);
        }
        if (command.SpecJson is not null || command.SpecPath is not null)
        {
            spec = LoadSpec(command);
            request = request with { Scenario = $"spec-{spec.Key}" };
        }
        else
        {
            request = ValidateRunRequest(catalog, request);
        }

        ConnectionStringWarning.PrintIfSupplied(request.ConnectionString);
        var connectionString = ResolveConnectionString(request.ConnectionString);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new SeedValidationException("connect", null, null, "No connection string provided.",
                "Set EMSEEDER_CONNECTION or use --connection-string.", "connection_required");
        }

        DatabaseGuard.Check(connectionString);
        var target = DatabaseGuard.FormatForDisplay(connectionString);
        Console.WriteLine($"Target database: {target}");

        var reset = request.Mode == SeedRunMode.ResetScenario;
        if (reset && !DatabaseGuard.ConfirmReset(connectionString, request.Scenario, command.YesFlag))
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

        Console.WriteLine($"Scenario: {request.Scenario}");
        Console.WriteLine($"Mode:     {request.Mode}");
        Console.WriteLine($"Seed:     {request.FakerSeed}");
        Console.WriteLine($"Tenant:   {request.Tenant}");

        var timer = Stopwatch.StartNew();
        Console.WriteLine("Connecting to database...");
        var (provider, db) = DbContextFactory.Create(connectionString);
        await using var services = provider;
        var connection = (Npgsql.NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection, ct);
        await SeedMigrations.EnsureAsync(db, ct, apply: !command.DryRun);
        connection.ReloadTypes();
        Console.WriteLine($"Database ready in {timer.Elapsed.TotalSeconds:F3}s.");

        var builder = new BuilderContext(db, request.FakerSeed, ct);
        var context = new SeedRunContext(builder, request.FakerSeed, request.Tenant, request.Mode,
            Guid.NewGuid().ToString("N"), request.Parameters, allowDestructiveOperations: reset);
        var registry = new SeedScenarioRegistry(builder);
        var scenario = spec is null ? null : new SpecScenario(builder, spec);
        var runner = new SeedScenarioRunner(registry, scenario is null ? null : _ => scenario);

        var report = await runner.RunAsync(request.Scenario, context, ct, dryRun: command.DryRun);
        report = report with { TargetDatabase = target, RecipeName = recipe?.Name };
        if (command.Json)
        {
            WriteJson(output, report);
        }
        else
        {
            var reportPath = await ReportWriter.WriteJsonReportAsync(report);
            ReportWriter.PrintConsoleSummary(report, reportPath);
        }
        return report.Succeeded ? 0 : 1;
    }

    private static SeedRunRequest ValidateRunRequest(ScenarioCatalog catalog, SeedRunRequest request)
    {
        var descriptor = catalog.Describe(request.Scenario)
            ?? throw new SeedValidationException("validate_scenario", request.Scenario, null,
                $"Unknown scenario: '{request.Scenario}'.", "Use 'list' to see available scenarios.");
        if (!SeedScenarioParameterValidator.TryValidate(descriptor, request.Parameters, out var parameters, out var error))
        {
            throw new SeedValidationException("validate_scenario", request.Scenario, "parameters", error!);
        }
        if (!descriptor.SupportedModes.Contains(request.Mode.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            throw new SeedValidationException("validate_scenario", request.Scenario, "mode",
                $"Scenario '{request.Scenario}' does not support mode '{request.Mode}'.",
                $"Supported modes: {string.Join(", ", descriptor.SupportedModes)}.");
        }
        return request with { Parameters = parameters };
    }

    private static SeedRecipe LoadRecipe(string path)
    {
        try
        {
            return RecipeLoader.Load(path);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            throw new SeedValidationException("validate_recipe", null, (ex as JsonException)?.Path, ex.Message,
                code: "invalid_recipe");
        }
    }

    private static SeedSpec LoadSpec(CliCommand command)
    {
        // EF metadata needs a provider and options, but never opens a connection.
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        try
        {
            var json = command.SpecJson ?? File.ReadAllText(command.SpecPath!);
            return SpecValidator.Parse(json, new ModelGraphEngine(new BuilderContext(db)));
        }
        catch (IOException ex)
        {
            throw SpecValidator.Error("spec-file", ex.Message);
        }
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

    private static void WriteJson(TextWriter output, object result) =>
        output.WriteLine(JsonSerializer.Serialize(result, JsonOptions));

    private static string? ResolveConnectionString(string? fromCli)
    {
        // Priority: CLI arg > env var > appsettings
        if (!string.IsNullOrWhiteSpace(fromCli))
        {
            return fromCli;
        }

        var envConn = Environment.GetEnvironmentVariable("EMSEEDER_CONNECTION");
        if (!string.IsNullOrWhiteSpace(envConn))
        {
            return envConn;
        }

        // Try loading from appsettings.Development.json
        try
        {
            var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.Development.json", optional: true)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();

            var connStr = config.GetConnectionString("DefaultConnection");
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                return connStr;
            }
        }
        catch
        {
            // Ignore config loading errors
        }

        return null;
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
