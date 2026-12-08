using Npgsql;

namespace EMSmart.Seeder;

/// <summary>
/// Refuses to touch anything but a local scratch database. Every seed and clean checks
/// the connection string first and the DATABASE-scope local-v1 marker once connected.
/// </summary>
internal static class DatabaseGuard
{
    private static readonly HashSet<string> _localHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost", "127.0.0.1", "::1", "host.docker.internal", "postgres", "postgres.local", "ems-postgres", "ems-localstack-postgres"
    };
    private static readonly string[] _forbiddenNameTokens = ["prod", "production", "stage", "staging", "preprod"];

    /// <summary>Validates the connection string and returns its host.</summary>
    public static string Check(string? connectionString) => Parse(connectionString).Host!;

    public static NpgsqlConnectionStringBuilder Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No connection string provided. Set EMSEEDER_CONNECTION or use --connection-string.");
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Invalid PostgreSQL connection string.", ex);
        }

        if (string.IsNullOrWhiteSpace(builder.Host) || builder.Host.Contains(',', StringComparison.Ordinal) ||
            !_localHosts.Contains(builder.Host))
        {
            throw new InvalidOperationException("Database guard rejected the target host.");
        }
        if (string.IsNullOrWhiteSpace(builder.Database))
        {
            throw new InvalidOperationException("Database name is required.");
        }

        var database = builder.Database.ToLowerInvariant();
        var allowedName = database is "ems-dev" or "ems-local" or "emsmart-seeder-tests" ||
            database.EndsWith("-dev") || database.EndsWith("-local") || database.EndsWith("-test") || database.EndsWith("-tests");
        if (_forbiddenNameTokens.Any(database.Contains) || !allowedName)
        {
            throw new InvalidOperationException(
                $"Database guard rejected target database name '{builder.Database}'. " +
                $"Use a local scratch name ending in -local, -dev, -test, or -tests (for example '{builder.Database}-local'), " +
                "and never include prod, production, stage, staging, or preprod.");
        }
        return builder;
    }

    /// <summary>Requires the connected database to carry the emsmart.seeder_target=local-v1 DATABASE setting.</summary>
    public static async Task ValidateConnectedAsync(NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand("""
            SELECT current_database(), inet_server_addr()::text, inet_server_port(),
                   EXISTS (SELECT 1 FROM pg_db_role_setting s CROSS JOIN unnest(s.setconfig) c
                           WHERE s.setdatabase = (SELECT oid FROM pg_database WHERE datname = current_database())
                             AND s.setrole = 0 AND c = 'emsmart.seeder_target=local-v1')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var database = reader.GetString(0);
        var server = $"{(reader.IsDBNull(1) ? "unknown" : reader.GetString(1))}:{(reader.IsDBNull(2) ? "unknown" : reader.GetInt32(2).ToString())}";
        if (!string.Equals(database, connection.Database, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Database guard rejected connected database '{database}' (expected '{connection.Database}') at {server}.");
        }
        if (!reader.GetBoolean(3))
        {
            throw new InvalidOperationException(
                $"Database guard rejected '{database}' at {server}: required DATABASE-scope marker emsmart.seeder_target=local-v1 is missing.");
        }
    }

    /// <summary>Clean is restricted to the e2 Docker Postgres on loopback port 5433.</summary>
    public static NpgsqlConnectionStringBuilder CheckLocalDockerOperation(string connectionString)
    {
        var parsed = Parse(connectionString);
        var isLoopback = string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            parsed.Host is "127.0.0.1" or "::1";
        if (!isLoopback || parsed.Port != 5433)
        {
            throw new InvalidOperationException("Database clean is restricted to the local Docker database on port 5433.");
        }
        return parsed;
    }

    public static string FormatForDisplay(string connectionString) => FormatForDisplay(Parse(connectionString));

    /// <summary>Formats a connection string that <see cref="Parse"/> already accepted.</summary>
    public static string FormatForDisplay(NpgsqlConnectionStringBuilder builder) =>
        $"Host={builder.Host}, Database={builder.Database}, Username={builder.Username}";

    public static bool ConfirmReset(string connectionString, string scenario, bool yesFlag) => yesFlag || Confirm(
        $"WARNING: reset-scenario deletes data owned by '{scenario}' and seeds it again.", connectionString);

    public static bool ConfirmDatabaseOperation(string operation, string connectionString, bool yesFlag) => yesFlag || Confirm(
        $"WARNING: '{operation}' is destructive.", connectionString);

    private static bool Confirm(string warning, string connectionString)
    {
        Console.WriteLine();
        Console.WriteLine(warning);
        Console.WriteLine($"Target: {(TryFormat(connectionString) ?? "unknown")}");
        Console.Write("Type 'yes' to continue, or anything else to cancel: ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "yes" or "y";
    }

    private static string? TryFormat(string connectionString)
    {
        try
        {
            return FormatForDisplay(connectionString);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
