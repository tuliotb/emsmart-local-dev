using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using Npgsql;

namespace EMSmart.Seeder.Services;

/// <summary>
/// Local database guardrail that rejects non-local connection strings and
/// enforces confirmation for destructive operations.
/// </summary>
internal sealed class DatabaseGuard
{
    /// <summary>
    /// Checks that the connection string points to a local database.
    /// Throws if host is not local.
    /// Returns the parsed host name.
    /// </summary>
    public static string Check(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No connection string provided. Specify a connection string as an argument, in appsettings.Development.json, or via the EMSEEDER_CONNECTION environment variable.");
        }

        var parsed = SeedTargetDatabaseGuard.ValidateStatic(connectionString);
        var host = parsed.Host;
        if (host == null)
        {
            throw new InvalidOperationException("Could not parse host from connection string. Connection strings should use the format 'Host=...;Database=...;...'.");
        }

        return host;
    }

    /// <summary>
    /// Requires user confirmation for destructive reset-scenario mode.
    /// Returns true if the operation should proceed.
    /// </summary>
    public static bool ConfirmReset(string connectionString, string scenario, bool yesFlag)
    {
        if (yesFlag)
        {
            return true;
        }

        var host = ExtractHost(connectionString) ?? "unknown";
        Console.WriteLine();
        Console.WriteLine($"⚠️  WARNING: You are about to run 'reset-scenario' mode.");
        Console.WriteLine($"   Target: {host}");
        Console.WriteLine($"   Scenario: {scenario}");
        Console.WriteLine($"   This will DELETE scenario-owned data and re-seed it.");
        Console.WriteLine();
        Console.Write("Type 'yes' to continue, or anything else to cancel: ");
        var response = Console.ReadLine()?.Trim().ToLowerInvariant();
        return response == "yes" || response == "y";
    }

    public static NpgsqlConnectionStringBuilder CheckLocalDockerOperation(string connectionString)
    {
        var parsed = SeedTargetDatabaseGuard.ValidateStatic(connectionString);
        if (parsed.Host is not ("localhost" or "127.0.0.1" or "::1") || parsed.Port != 5433)
        {
            throw new InvalidOperationException("Database clean and rebuild are restricted to the local Docker database on port 5433.");
        }
        return parsed;
    }

    public static bool ConfirmDatabaseOperation(string operation, string connectionString, bool yesFlag)
    {
        if (yesFlag)
        {
            return true;
        }

        Console.WriteLine();
        Console.WriteLine($"WARNING: '{operation}' is destructive.");
        Console.WriteLine($"Target: {FormatForDisplay(connectionString)}");
        Console.Write("Type 'yes' to continue, or anything else to cancel: ");
        var response = Console.ReadLine()?.Trim();
        return response is not null && response.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractHost(string connectionString)
    {
        try
        {
            return SeedTargetDatabaseGuard.ValidateStatic(connectionString).Host;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Formats connection string info for display (hides password).
    /// </summary>
    public static string FormatForDisplay(string connectionString)
    {
        return SeedTargetDatabaseGuard.FormatForDisplay(connectionString);
    }
}
