using System.Collections;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EMSmart.LocalCli;

internal static class AppEnvironment
{
    internal const string Region = "us-east-1";
    internal const string LocalAccount = "000000000000";
    internal const string LokiUrl = "http://127.0.0.1:3100";
    internal const string OtlpEndpoint = "http://127.0.0.1:4317";
    internal const int ApiPort = 5001;
    internal const int BillingRulesPort = 5002;
    internal const int AuditInboxPort = 5088;
    internal const int FrontendPort = 4200;
    // A cold Angular build can take close to two minutes.
    internal const int FrontendWaitTimeoutSeconds = 300;

    private static readonly HashSet<string> _otherServiceQueues = new(
        ["audit-queue", "scheduled-queue", "emsafe-events-queue", "billing-rules-v2-queue", "identity-verification-request-queue"],
        StringComparer.Ordinal);

    internal static string QueueUrl(string db, string queueName) =>
        $"{Floci.Url}/{LocalAccount}/{Floci.QueuePrefix(db)}{queueName}";

    internal static Dictionary<string, string> WorkerQueues(string backend, string db)
    {
        var allQueues = Floci.QueueNames(backend);
        var workerDir = Path.Combine(backend, "src", "WorkerApp");
        var workerIds = ReadQueueEntries(workerDir).Select(entry => entry.Id).Where(id => !_otherServiceQueues.Contains(id));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in workerIds)
        {
            if (allQueues.TryGetValue(id, out var queueName))
            {
                result[id] = QueueUrl(db, queueName);
            }
        }
        return result;
    }

    internal static string RequireValidWorkerQueue(string backend, string db, string queueId)
    {
        var queues = WorkerQueues(backend, db);
        if (!queues.ContainsKey(queueId))
        {
            throw new CliException($"Unknown WorkerApp queue '{queueId}'. Choose one of: {string.Join(", ", queues.Keys.Order(StringComparer.Ordinal))}.");
        }
        return queueId;
    }

    internal static string AuditQueueUrl(string backend, string db)
    {
        var queues = Floci.QueueNames(backend);
        if (!queues.TryGetValue("audit-queue", out var queueName))
        {
            throw new CliException("Could not find 'audit-queue' in backend appsettings.");
        }
        return QueueUrl(db, queueName);
    }

    internal static void ClearAmbientEnvironment(ProcessStartInfo start)
    {
        foreach (var key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("AWS_", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("__", StringComparison.Ordinal) ||
                key.StartsWith("EMSEEDER_", StringComparison.OrdinalIgnoreCase))
            {
                start.Environment.Remove(key);
            }
        }
    }

    internal static Dictionary<string, string> BuildAppEnvironment(
        string serviceName,
        string backend,
        string projectDir,
        string db,
        int? port = null,
        bool publishAuditLogs = true,
        string? workerQueueId = null,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        if (File.Exists(Path.Combine(projectDir, "override-appsettings.json")))
        {
            throw new CliException($"{projectDir}/override-appsettings.json overrides the local settings. Move it aside before starting.");
        }

        var queues = Floci.QueueNames(backend);
        var workerQueues = WorkerQueues(backend, db);
        if (workerQueueId is not null && !workerQueues.ContainsKey(workerQueueId))
        {
            throw new CliException($"Unknown WorkerApp queue '{workerQueueId}'. Choose one of: {string.Join(", ", workerQueues.Keys.Order(StringComparer.Ordinal))}.");
        }

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var merged = ReadMergedSettings(projectDir);

        // Redirect any external BaseUrl/ServiceUrl settings to the local discard port.
        foreach (var pair in Flatten(merged))
        {
            if (pair.Key.EndsWith(":BaseUrl", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.EndsWith(":ServiceUrl", StringComparison.OrdinalIgnoreCase))
            {
                env[pair.Key.Replace(":", "__", StringComparison.Ordinal)] = "http://127.0.0.1:9";
            }
        }

        var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["DOTNET_ROLL_FORWARD"] = "LatestPatch",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["ConnectionStrings__DefaultConnection"] = Postgres.ConnectionString(db),
            ["LocalDevelopment__Enabled"] = "true",
            ["LocalDevelopment__PublishAuditLogs"] = publishAuditLogs ? "true" : "false",
            ["LocalDevelopment__Identity__DisplayName"] = "Local Developer",
            ["LocalE2E__ApplyMigrations"] = "false",
            // Only the Billing Rules worker reads this. Its seeding skips rules and triggers that
            // already exist, so each start adds rules new to the backend without touching edits.
            ["LocalE2E__SeedBillingRulesMetadata"] = serviceName == "billing-rules-worker" ? "true" : "false",
            ["FeatureManagement__Enabled"] = "false",
            ["FeatureFlags__enable_gps_coordinates"] = "true",
            ["FeatureFlags__enable_tlo_eligibility_processing"] = "false",
            ["MelissaApi__UseRealMelissa"] = "false",
            ["Mapbox__ApiUrl"] = "http://127.0.0.1:9",
            ["Mapbox__Key"] = "local-not-a-real-key",
            ["Redis__Host"] = "127.0.0.1",
            ["Redis__Port"] = "6379",
            ["AWS_EC2_METADATA_DISABLED"] = "true",
            ["AWS_PROFILE"] = "",
            ["AWS__Profile"] = "",
            ["AWS_REGION"] = Region,
            ["AWS_DEFAULT_REGION"] = Region,
            ["AWS__Region"] = Region,
            ["AWS_ENDPOINT_URL"] = Floci.Url,
            ["AWS__ServiceURL"] = Floci.Url,
            ["AWS_ACCESS_KEY_ID"] = "test",
            ["AWS_SECRET_ACCESS_KEY"] = "test",
            ["S3ResourceManager__serviceUrl"] = Floci.Url,
            ["SqsQueueManager__serviceUrl"] = Floci.Url,
            ["S3ResourceManager__region"] = Region,
            ["S3ResourceManager__bucketName"] = "emsmart2-dev",
            ["SqsTriggerConsumer__VisibilityTimeoutSeconds"] = "30",
            ["BillingRulesV2PostProcessing__IdentityVerificationQueueUrl"] = QueueUrl(db, "emsmart2-identity-verification-dev"),
            ["ENABLE_GRACEFUL_SHUTDOWN"] = "true",
            ["Serilog__Using__0"] = "Serilog.Sinks.Grafana.Loki",
            ["Serilog__WriteTo__0__Name"] = "GrafanaLoki",
            ["Serilog__WriteTo__0__Args__uri"] = LokiUrl,
            ["Serilog__WriteTo__0__Args__labels__0__key"] = "service_name",
            ["Serilog__WriteTo__0__Args__labels__0__value"] = serviceName,
            ["Serilog__WriteTo__0__Args__labels__1__key"] = "db",
            ["Serilog__WriteTo__0__Args__labels__1__value"] = db,
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = OtlpEndpoint,
            ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "grpc",
            ["OpenTelemetry__Endpoint"] = OtlpEndpoint
        };
        if (queues.TryGetValue("billing-rules-v2-queue", out var billingRulesQueue))
        {
            defaults["SqsTriggerConsumer__QueueUrl"] = QueueUrl(db, billingRulesQueue);
        }
        foreach (var pair in defaults)
        {
            env[pair.Key] = pair.Value;
        }

        if (port is int httpPort)
        {
            env["ASPNETCORE_URLS"] = $"http://127.0.0.1:{httpPort}";
        }
        if (workerQueueId is not null)
        {
            env["QueueMessageTransport__queueId"] = workerQueueId;
        }

        if (merged["AwsCredentialManager"]?["secrets"] is JsonObject secrets)
        {
            foreach (var secret in secrets)
            {
                env[$"AwsCredentialManager__secrets__{secret.Key}"] = $"emsmart-local/{secret.Key}";
            }
        }

        foreach (var entry in ReadQueueEntries(projectDir))
        {
            if (!queues.TryGetValue(entry.Id, out var queueName))
            {
                continue;
            }
            var prefix = $"QueueManager__queues__{entry.Index}__Configuration";
            env[$"{prefix}__ServiceUrl"] = Floci.Url;
            env[$"{prefix}__QueueUrl"] = QueueUrl(db, queueName);
            env[$"{prefix}__Region"] = Region;
            if (workerQueues.ContainsKey(entry.Id))
            {
                env[$"{prefix}__PoolingMaxTimeout"] = "1";
            }
        }

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                env[key] = value;
            }
        }

        return env;
    }

    internal static Dictionary<string, string> BuildAuditInboxEnvironment(string backend, string db) => new(StringComparer.Ordinal)
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development",
        ["DOTNET_ENVIRONMENT"] = "Development",
        ["DOTNET_ROLL_FORWARD"] = "LatestPatch",
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{AuditInboxPort}",
        ["AuditInbox__DataDirectory"] = Path.Combine(LocalStack.StateDirectory(), "audit-inbox"),
        ["AuditInbox__QueueUrl"] = AuditQueueUrl(backend, db),
        ["AuditInbox__Region"] = Region,
        ["AWS_EC2_METADATA_DISABLED"] = "true",
        ["AWS_ACCESS_KEY_ID"] = "test",
        ["AWS_SECRET_ACCESS_KEY"] = "test",
        ["AWS_REGION"] = Region,
        ["AWS_DEFAULT_REGION"] = Region
    };

    internal static void Apply(ProcessStartInfo start, IReadOnlyDictionary<string, string> env)
    {
        ClearAmbientEnvironment(start);
        foreach (var (key, value) in env)
        {
            start.Environment[key] = value;
        }
    }

    private sealed record QueueEntry(int Index, string Id);

    private static List<QueueEntry> ReadQueueEntries(string projectDir)
    {
        var baseline = ReadJsonObject(Path.Combine(projectDir, "appsettings.json"))["QueueManager"]?["queues"] as JsonArray ?? [];
        var overrides = ReadJsonObject(Path.Combine(projectDir, "appsettings.Development.json"))["QueueManager"]?["queues"] as JsonArray ?? [];
        var entries = new List<QueueEntry>();
        for (var i = 0; i < Math.Max(baseline.Count, overrides.Count); i++)
        {
            var original = i < baseline.Count ? baseline[i] : null;
            var development = i < overrides.Count ? overrides[i] : null;
            var id = (string?)(development?["Id"] ?? original?["Id"]);
            if (!string.IsNullOrEmpty(id))
            {
                entries.Add(new QueueEntry(i, id));
            }
        }
        return entries;
    }

    private static JsonObject ReadMergedSettings(string projectDir)
    {
        var merged = ReadJsonObject(Path.Combine(projectDir, "appsettings.json"));
        var development = ReadJsonObject(Path.Combine(projectDir, "appsettings.Development.json"));
        MergeInto(merged, development);
        return merged;
    }

    private static void MergeInto(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (value is JsonObject srcObj && target[key] is JsonObject dstObj)
            {
                MergeInto(dstObj, srcObj);
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }
    }

    private static IEnumerable<KeyValuePair<string, string?>> Flatten(JsonNode? node, string prefix = "")
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                var next = prefix.Length == 0 ? key : $"{prefix}:{key}";
                foreach (var pair in Flatten(value, next))
                {
                    yield return pair;
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
            {
                var next = prefix.Length == 0 ? i.ToString() : $"{prefix}:{i}";
                foreach (var pair in Flatten(arr[i], next))
                {
                    yield return pair;
                }
            }
        }
        else if (prefix.Length > 0)
        {
            yield return new KeyValuePair<string, string?>(prefix, node?.ToString());
        }
    }

    private static readonly Regex _featureFlagConstRegex = new(
        @"public\s+const\s+string\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*""(?<value>[^""]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static (HashSet<string> Keys, Dictionary<string, string> Aliases) KnownFeatureFlags(string backend)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Register(string key, string? alias = null)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }
            keys.Add(key);
            aliases.TryAdd(NormalizeFlagName(key), key);
            if (!string.IsNullOrWhiteSpace(alias))
            {
                aliases.TryAdd(alias, key);
                aliases.TryAdd(NormalizeFlagName(alias), key);
            }
        }

        foreach (var project in new[] { "WebApi", "WorkerApp" })
        {
            var merged = ReadMergedSettings(Path.Combine(backend, "src", project));
            if (merged["FeatureFlags"] is JsonObject flags)
            {
                foreach (var (flagName, _) in flags)
                {
                    Register(flagName);
                }
            }
        }

        var commonFlagsPath = Path.Combine(backend, "integration", "EmsmartCommon", "src", "AppConfig", "Services", "FeatureFlags.cs");
        if (File.Exists(commonFlagsPath))
        {
            foreach (Match match in _featureFlagConstRegex.Matches(File.ReadAllText(commonFlagsPath)))
            {
                Register(match.Groups["value"].Value, match.Groups["name"].Value);
            }
        }

        return (keys, aliases);
    }

    internal static void ValidateFeatureOverrides(string backend, IReadOnlyDictionary<string, string> overrides, ConsoleOutput output)
    {
        var featureNames = overrides.Keys
            .Where(key => key.StartsWith("FeatureFlags__", StringComparison.Ordinal))
            .Select(key => key["FeatureFlags__".Length..])
            .ToArray();
        if (featureNames.Length == 0)
        {
            return;
        }

        var (knownKeys, aliases) = KnownFeatureFlags(backend);
        foreach (var name in featureNames)
        {
            if (knownKeys.Contains(name))
            {
                continue;
            }
            if (aliases.TryGetValue(name, out var suggestion) || aliases.TryGetValue(NormalizeFlagName(name), out suggestion))
            {
                throw new CliException(
                    $"Unknown feature flag '{name}'. Did you mean '{suggestion}'? E2 feature flags use snake_case.");
            }
            if (name.Any(char.IsUpper))
            {
                output.Info(
                    $"WARNING: Feature flag '{name}' was not found in appsettings or EmsmartCommon FeatureFlags. E2 feature flags usually use snake_case (for example '{ToSnakeCase(name)}').");
            }
        }
    }

    private static string NormalizeFlagName(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string ToSnakeCase(string value)
    {
        var chars = new List<char>(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsUpper(ch) && i > 0 && value[i - 1] != '_' &&
                (char.IsLower(value[i - 1]) || (i + 1 < value.Length && char.IsLower(value[i + 1]))))
            {
                chars.Add('_');
            }
            chars.Add(char.ToLowerInvariant(ch));
        }
        return new string(chars.ToArray());
    }

    private static JsonObject ReadJsonObject(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
