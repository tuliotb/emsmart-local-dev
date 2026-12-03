using Npgsql;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;

public static class SeedTargetDatabaseGuard
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "127.0.0.1",
        "::1",
        "host.docker.internal",
        "postgres",
        "postgres.local",
        "ems-postgres",
        "ems-localstack-postgres"
    };
    private static readonly string[] ForbiddenDatabaseTokens = ["prod", "production", "stage", "staging", "preprod"];

    public static NpgsqlConnectionStringBuilder ValidateStatic(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No connection string provided.");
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

        if (string.IsNullOrWhiteSpace(builder.Host)
            || builder.Host.Contains(',', StringComparison.Ordinal)
            || !Hosts.Contains(builder.Host))
        {
            throw new InvalidOperationException("Database guard rejected the target host.");
        }

        if (string.IsNullOrWhiteSpace(builder.Database))
        {
            throw new InvalidOperationException("Database name is required.");
        }

        var database = builder.Database.ToLowerInvariant();
        var hasAllowedName = database is "ems-dev" or "ems-local" or "emsmart-seeder-tests"
            || database.EndsWith("-dev")
            || database.EndsWith("-local")
            || database.EndsWith("-test")
            || database.EndsWith("-tests");

        if (ForbiddenDatabaseTokens.Any(database.Contains) || !hasAllowedName)
        {
            throw new InvalidOperationException(
                $"Database guard rejected target database name '{builder.Database}'. " +
                $"Use a local scratch name ending in -local, -dev, -test, or -tests (for example '{builder.Database}-local'), " +
                "and never include prod, production, stage, staging, or preprod.");
        }

        return builder;
    }

    public static async Task ValidateConnectedAsync(NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand("""
            SELECT current_database(), inet_server_addr()::text, inet_server_port(), current_setting('emsmart.seeder_target', true),
                   EXISTS (SELECT 1 FROM pg_db_role_setting s CROSS JOIN unnest(s.setconfig) c
                           WHERE s.setdatabase = (SELECT oid FROM pg_database WHERE datname = current_database())
                             AND s.setrole = 0 AND c = 'emsmart.seeder_target=local-v1')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var currentDatabase = reader.GetString(0);
        var serverAddress = reader.IsDBNull(1) ? "unknown" : reader.GetString(1);
        var serverPort = reader.IsDBNull(2) ? "unknown" : reader.GetInt32(2).ToString();
        if (!string.Equals(currentDatabase, connection.Database, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Database guard rejected connected database '{currentDatabase}' (expected '{connection.Database}') at {serverAddress}:{serverPort}.");
        }

        if (!reader.GetBoolean(4))
        {
            throw new InvalidOperationException($"Database guard rejected '{currentDatabase}' at {serverAddress}:{serverPort}: required DATABASE-scope marker emsmart.seeder_target=local-v1 is missing.");
        }
    }

    public static string FormatForDisplay(string connectionString)
    {
        var builder = ValidateStatic(connectionString);
        return $"Host={builder.Host}, Database={builder.Database}, Username={builder.Username}";
    }
}