using System.Globalization;
using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal sealed record DockerStatus(bool Available, Dictionary<string, string> ContainerPorts, string? Error);

internal sealed class Postgres(ProcessRunner processes)
{
    internal const string Container = "local-development-db-1";
    internal const string DefaultDatabase = "emsmart-local";
    internal const string TargetMarker = "local-v1";

    private static readonly Regex _databaseName = new(@"\A[A-Za-z0-9_-]{1,63}\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> _reserved = new(["postgres", "template0", "template1"], StringComparer.OrdinalIgnoreCase);
    private static readonly string[] _forbiddenTokens = ["prod", "production", "stage", "staging", "preprod"];

    internal static string RequireSafeDatabase(string name)
    {
        if (!_databaseName.IsMatch(name) || _reserved.Contains(name))
        {
            throw new CliException($"Unsafe database name '{name}': use 1 to 63 letters, digits, '_' or '-', never postgres/template0/template1.");
        }
        return name;
    }

    internal static string RequireLocalScratchDatabase(string name)
    {
        RequireSafeDatabase(name);
        var lower = name.ToLowerInvariant();
        var allowed = lower is "ems-dev" or "ems-local" or "emsmart-seeder-tests"
            || lower.EndsWith("-dev", StringComparison.Ordinal)
            || lower.EndsWith("-local", StringComparison.Ordinal)
            || lower.EndsWith("-test", StringComparison.Ordinal)
            || lower.EndsWith("-tests", StringComparison.Ordinal);
        if (_forbiddenTokens.Any(lower.Contains) || !allowed)
        {
            throw new CliException(
                $"Database name '{name}' is not a valid local scratch name. " +
                $"End the name with -local, -dev, -test, or -tests (for example '{name}-local'), " +
                "and never include prod, production, stage, staging, or preprod.");
        }
        return name;
    }

    internal static string ConnectionString(string db) =>
        $"Host=127.0.0.1;Port=5433;Database={RequireSafeDatabase(db)};Username=postgres;Password=root123";

    internal static string Identifier(string name) => $"\"{RequireSafeDatabase(name)}\"";

    internal static bool NeedsAdoption(string db, string marker, bool adopt)
    {
        if (marker == TargetMarker)
        {
            return false;
        }
        if (!adopt)
        {
            throw new CliException($"{db} has tables but no {TargetMarker} marker. Refusing to touch it. Pass --adopt only with approval to mark it as a local scratch database.");
        }
        return true;
    }

    internal static Dictionary<string, string> ParseContainerPorts(string stdout)
    {
        var containers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            var name = (tab >= 0 ? line[..tab] : line).Trim();
            var ports = tab >= 0 ? line[(tab + 1)..].Trim() : "";
            if (name.Length > 0)
            {
                containers[name] = ports;
            }
        }
        return containers;
    }

    public async Task<DockerStatus> ProbeDockerAsync()
    {
        try
        {
            var result = await processes.RunAsync(["docker", "ps", "--format", "{{.Names}}\t{{.Ports}}"], timeoutSeconds: 15);
            if (!result.Ok)
            {
                return new DockerStatus(false, new Dictionary<string, string>(StringComparer.Ordinal), result.ErrorOutput.Trim());
            }
            return new DockerStatus(true, ParseContainerPorts(result.Stdout), null);
        }
        catch (CliException ex)
        {
            return new DockerStatus(false, new Dictionary<string, string>(StringComparer.Ordinal), ex.Message);
        }
    }

    public async Task<HashSet<string>> RunningContainersAsync()
    {
        var status = await ProbeDockerAsync();
        return status.Available ? status.ContainerPorts.Keys.ToHashSet(StringComparer.Ordinal) : [];
    }

    public async Task RequireRunningAsync()
    {
        var status = await ProbeDockerAsync();
        if (!status.Available)
        {
            var detail = string.IsNullOrWhiteSpace(status.Error) ? "" : $" ({Program.Tail(status.Error, 300)})";
            throw new CliException($"Docker is not available or not running. Start Docker Desktop / Docker Engine first.{detail}");
        }
        if (!status.ContainerPorts.ContainsKey(Container))
        {
            throw new CliException($"{Container} is not running. Run {Doctor.StartContainersCommand} first.");
        }
    }

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";

    private static async Task<string> QueryAsync(ProcessRunner runner, string sql, string db = "postgres")
    {
        var result = await runner.RunAsync(
            ["docker", "exec", "-i", Container, "psql", "-X", "-U", "postgres", "-d", db, "-At", "-v", "ON_ERROR_STOP=1"],
            timeoutSeconds: 120, input: sql);
        if (!result.Ok)
        {
            throw new CliException($"psql failed ({db}): {result.ErrorOutput.Trim()}");
        }
        return result.Stdout.Trim();
    }

    public async Task<bool> ExistsAsync(string db) =>
        await QueryAsync(processes, $"SELECT 1 FROM pg_database WHERE datname = {Literal(db)};") == "1";

    public async Task<string[]> ListDatabasesAsync()
    {
        var raw = await QueryAsync(processes,
            "SELECT datname FROM pg_database WHERE datistemplate = false ORDER BY datname;");
        return string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<int> TableCountAsync(string db) =>
        await CountAsync("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public';", db);

    public async Task<bool> HasTablesAsync(string db) =>
        await QueryAsync(processes, """
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema NOT IN ('information_schema', 'pg_catalog')
                AND table_schema NOT LIKE 'pg_temp_%' AND table_schema NOT LIKE 'pg_toast%'
            );
            """, db) == "t";

    public Task<string> MarkerAsync(string db) =>
        QueryAsync(processes, "SELECT coalesce(current_setting('emsmart.seeder_target', true), '');", db);

    public async Task<Dictionary<string, int>> MigrationCountsAsync(string db)
    {
        var history = (await QueryAsync(processes, """
            SELECT to_regclass('public."__EFMigrationsHistory"') IS NOT NULL,
                   to_regclass('billing_rules."__EFMigrationsHistory"') IS NOT NULL;
            """, db)).Split('|');
        return new Dictionary<string, int>
        {
            ["e2"] = history[0] == "t" ? await CountAsync("""SELECT count(*) FROM public."__EFMigrationsHistory";""", db) : 0,
            ["br"] = history[1] == "t" ? await CountAsync("""SELECT count(*) FROM billing_rules."__EFMigrationsHistory";""", db) : 0
        };
    }

    public Task CreateAsync(string db) => QueryAsync(processes, $"CREATE DATABASE {Identifier(db)};");

    public Task DropDatabaseAsync(string db) =>
        QueryAsync(processes, $"DROP DATABASE IF EXISTS {Identifier(db)} WITH (FORCE);");

    public Task DropStagingAsync(string db) =>
        QueryAsync(new ProcessRunner(CancellationToken.None), $"DROP DATABASE IF EXISTS {Identifier(db)} WITH (FORCE);");

    public Task PublishTemplateAsync(string staging, string template) =>
        QueryAsync(processes, $"""
            DROP DATABASE IF EXISTS {Identifier(template)} WITH (FORCE);
            ALTER DATABASE {Identifier(staging)} RENAME TO {Identifier(template)};
            """);

    public Task CloneAsync(string template, string db, bool exists) => QueryAsync(processes, $"""
        {(exists ? $"DROP DATABASE {Identifier(db)} WITH (FORCE);" : "")}
        CREATE DATABASE {Identifier(db)} TEMPLATE {Identifier(template)};
        {MarkSql(db)}
        """);

    public Task MarkAsync(string db) => QueryAsync(processes, MarkSql(db));

    private static string MarkSql(string db) =>
        $"ALTER DATABASE {Identifier(db)} SET emsmart.seeder_target = {Literal(TargetMarker)};";

    private async Task<int> CountAsync(string sql, string db) =>
        int.Parse(await QueryAsync(processes, sql, db), CultureInfo.InvariantCulture);
}
