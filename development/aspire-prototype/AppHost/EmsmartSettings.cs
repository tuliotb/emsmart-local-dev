using System.Collections;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;

// E2 uses custom configuration keys rather than Aspire's client integrations.
// Keep that translation here; Aspire owns builds, processes and containers.
internal sealed class EmsmartSettings
{
    private readonly string _awsEndpoint;
    private readonly string _awsProfile;
    private readonly string _account;
    private readonly string _secretPrefix;
    private readonly string _queuePrefix;
    private readonly Dictionary<string, string> _queues = new();

    public string Backend { get; }
    // Starts Billing Rules V2: src/BillingRules is E2's in-repo worker, not the retired external Billing Rules repo.
    public bool IncludeBillingRules { get; }
    public bool MountDockerSocket { get; }
    public string Profile { get; }
    public bool ApiOnly => string.Equals(Profile, "api", StringComparison.OrdinalIgnoreCase);
    public string OtlpTarget { get; }
    public bool IncludeFrontend { get; }
    public string? Frontend { get; }
    public string? IdentityVerification { get; }
    public string DatabaseName { get; }
    public bool ExternalDatabase { get; }
    public bool RealAws { get; }
    public string Region { get; }
    public IReadOnlyDictionary<string, string> WorkerQueues { get; }
    public string WorkerQueueId { get; }
    public bool IncludeWorker { get; }
    public bool AutoStartWorker { get; }
    public string AuditQueueUrl => QueueUrl(_queues["audit-queue"]);
    private readonly string _localDisplayName;

    public EmsmartSettings(IConfiguration configuration, string appHostDirectory)
    {
        _localDisplayName = configuration["LocalDevelopment:Identity:DisplayName"] ?? "Local Developer";
        // Aspire tooling (seeder, audit-inbox, test data) always comes from this checkout.
        // Emsmart:Backend can point the apps at any other backend worktree.
        var toolingRoot = Path.GetFullPath("../../..", appHostDirectory);
        var local = ReadLocalSettings(toolingRoot);
        var backend = configuration["Emsmart:Backend"];
        if (string.IsNullOrWhiteSpace(backend))
        {
            backend = local["backend"];
        }

        Backend = string.IsNullOrWhiteSpace(backend) ? toolingRoot : Path.GetFullPath(backend, toolingRoot);
        if (!File.Exists(Path.Combine(Backend, "src", "WebApi", "WebAPI.csproj")))
        {
            throw new InvalidOperationException($"Could not find src/WebApi/WebAPI.csproj in '{Backend}'. " +
                "Pass --Emsmart:Backend=<path> or configure backend in dev.local.json.");
        }

        var backendLocal = Backend == toolingRoot ? local : ReadLocalSettings(Backend);
        Profile = (configuration["Emsmart:Profile"] ?? "full").ToLowerInvariant();
        if (Profile is not ("full" or "api"))
        {
            throw new InvalidOperationException($"Unknown Emsmart:Profile '{Profile}'. Choose 'full' or 'api'.");
        }
        OtlpTarget = configuration["Emsmart:OtlpTarget"] ?? (ApiOnly ? "lgtm" : "aspire");
        if (OtlpTarget is not ("aspire" or "lgtm"))
        {
            throw new InvalidOperationException($"Unknown Emsmart:OtlpTarget '{OtlpTarget}'. Choose 'aspire' or 'lgtm'.");
        }
        IncludeFrontend = !ApiOnly && configuration.GetValue("Emsmart:IncludeFrontend", true);
        IncludeBillingRules = configuration.GetValue("Emsmart:IncludeBillingRules", !ApiOnly);
        MountDockerSocket = !bool.TryParse(configuration["Emsmart:MountDockerSocket"], out var mountDockerSocket) || mountDockerSocket;
        if (IncludeFrontend)
        {
            Frontend = ResolveLocalPath("Frontend");
            if (string.IsNullOrWhiteSpace(Frontend))
            {
                throw new InvalidOperationException("Pass --Emsmart:Frontend=<path> or configure frontend in dev.local.json.");
            }
        }
        IdentityVerification = ApiOnly ? null : ResolveLocalPath("IdentityVerification");
        DatabaseName = configuration["Emsmart:Database"] ?? local["database"] ?? backendLocal["database"] ?? "emsmart-local";

        string? ResolveLocalPath(string key)
        {
            if (configuration[$"Emsmart:{key}"] is { } value)
            {
                return string.IsNullOrWhiteSpace(value) ? null : ResolvePath(value, Backend, toolingRoot);
            }
            if (local[key] is { } localValue)
            {
                return string.IsNullOrWhiteSpace(localValue) ? null : Path.GetFullPath(localValue, toolingRoot);
            }
            var backendValue = backendLocal[key];
            return string.IsNullOrWhiteSpace(backendValue) ? null : Path.GetFullPath(backendValue, Backend);
        }

        ExternalDatabase = configuration["Database:Mode"] == "external";
        RealAws = configuration["Aws:Mode"] == "real";
        Region = configuration["Aws:Region"] ?? "us-east-1";
        _awsProfile = configuration["Aws:Profile"] ?? "";
        _account = RealAws ? configuration["Aws:Account"] ?? "" : "000000000000";
        _secretPrefix = RealAws ? configuration["Aws:ResourcePrefix"] ?? "" : "emsmart-local";
        _awsEndpoint = RealAws ? "" : "http://127.0.0.1:4566";
        if (RealAws && (_awsProfile.Length == 0 || _account.Length != 12 || !_secretPrefix.StartsWith("emsmart-local-")))
        {
            throw new InvalidOperationException("Real AWS needs Aws:Profile, Account and an emsmart-local-* ResourcePrefix for existing sandbox resources.");
        }
        if (IdentityVerification is not null && (ExternalDatabase || RealAws))
        {
            throw new InvalidOperationException("Set Emsmart:IdentityVerification to an empty string when using an external database or real AWS.");
        }
        var scope = DatabaseName;
        if (ExternalDatabase)
        {
            var connection = new DbConnectionStringBuilder
            {
                ConnectionString = configuration.GetConnectionString("database")
                    ?? throw new InvalidOperationException("Set ConnectionStrings:database for the external database.")
            };
            scope = $"{connection["Host"]}:{(connection.TryGetValue("Port", out var port) ? port : 5432)}/{connection["Database"]}";
        }
        _queuePrefix = RealAws ? _secretPrefix + "-"
            : "local-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..12].ToLowerInvariant() + "-";
        foreach (var project in new[] { "src/WebApi", "src/WorkerApp" })
        {
            foreach (var queue in ReadSettings(Path.Combine(Backend, project)).GetSection("QueueManager:queues").GetChildren())
            {
                var id = queue["Id"]!;
                var name = queue["Configuration:QueueUrl"]?.Split('/').Last();
                if (!_queues.ContainsKey(id) && !string.IsNullOrEmpty(name))
                {
                    _queues.Add(id, _queuePrefix + name);
                }
            }
        }

        // These queues are publishers' destinations, but have consumers in other services.
        string[] otherServiceQueues = ["audit-queue", "scheduled-queue", "emsafe-events-queue",
            "billing-rules-v2-queue", "identity-verification-request-queue"];
        WorkerQueues = ReadSettings(Path.Combine(Backend, "src/WorkerApp"))
            .GetSection("QueueManager:queues").GetChildren()
            .Select(queue => queue["Id"]!)
            .Where(id => !otherServiceQueues.Contains(id))
            .ToDictionary(id => id, id => QueueUrl(_queues[id]));
        var explicitWorkerQueue = configuration["Emsmart:WorkerQueueId"];
        IncludeWorker = !ApiOnly || !string.IsNullOrWhiteSpace(explicitWorkerQueue);
        AutoStartWorker = !string.IsNullOrWhiteSpace(explicitWorkerQueue) || (!ApiOnly && IdentityVerification is not null);
        WorkerQueueId = !string.IsNullOrWhiteSpace(explicitWorkerQueue)
            ? explicitWorkerQueue
            : (IdentityVerification is null ? "worker-queue" : "identity-verification-queue");
        if (IncludeWorker && !WorkerQueues.ContainsKey(WorkerQueueId))
        {
            throw new InvalidOperationException($"Unknown WorkerApp queue '{WorkerQueueId}'. Choose one of: {string.Join(", ", WorkerQueues.Keys.Order())}.");
        }
    }

    public void Configure<T>(IResourceBuilder<T> app, string project, bool loki = true)
        where T : IResourceWithEnvironment
    {
        if (File.Exists(Path.Combine(project, "override-appsettings.json")))
        {
            throw new InvalidOperationException($"{project}/override-appsettings.json overrides the local settings. Move it aside before starting.");
        }
        app.WithEnvironment(context =>
        {
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            {
                var key = (string)variable.Key;
                if (key.StartsWith("AWS_") || key.Contains("__") || key.StartsWith("EMSEEDER_"))
                {
                    context.EnvironmentVariables[key] = "";
                }
            }
        });
        var environment = new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development", ["DOTNET_ENVIRONMENT"] = "Development",
            ["DOTNET_ROLL_FORWARD"] = "LatestPatch",
            ["LocalDevelopment__Enabled"] = "true", ["LocalE2E__ApplyMigrations"] = "false",
            ["LocalDevelopment__PublishAuditLogs"] = (!RealAws).ToString(),
            ["LocalDevelopment__Identity__DisplayName"] = _localDisplayName,
            ["LocalE2E__SeedBillingRulesMetadata"] = "false", ["FeatureManagement__Enabled"] = "false",
            ["FeatureFlags__enable_gps_coordinates"] = "true",
            ["FeatureFlags__enable_tlo_eligibility_processing"] = (IdentityVerification is not null).ToString(),
            ["MelissaApi__UseRealMelissa"] = "false", ["Mapbox__ApiUrl"] = "http://127.0.0.1:9",
            ["Mapbox__Key"] = "local-not-a-real-key", ["Redis__Host"] = "127.0.0.1", ["Redis__Port"] = "6379",
            ["AWS_EC2_METADATA_DISABLED"] = "true", ["AWS_PROFILE"] = _awsProfile, ["AWS__Profile"] = _awsProfile,
            ["AWS_REGION"] = Region, ["AWS_DEFAULT_REGION"] = Region, ["AWS__Region"] = Region,
            ["AWS_ENDPOINT_URL"] = _awsEndpoint, ["AWS__ServiceURL"] = _awsEndpoint,
            ["AWS_ACCESS_KEY_ID"] = RealAws ? "" : "test", ["AWS_SECRET_ACCESS_KEY"] = RealAws ? "" : "test",
            ["S3ResourceManager__serviceUrl"] = _awsEndpoint, ["SqsQueueManager__serviceUrl"] = _awsEndpoint,
            ["S3ResourceManager__region"] = Region, ["S3ResourceManager__bucketName"] = RealAws ? _secretPrefix : "emsmart2-dev",
            ["SqsTriggerConsumer__QueueUrl"] = QueueUrl(_queues["billing-rules-v2-queue"]),
            ["SqsTriggerConsumer__VisibilityTimeoutSeconds"] = "30",
            ["BillingRulesV2PostProcessing__IdentityVerificationQueueUrl"] = QueueUrl(_queuePrefix + "emsmart2-identity-verification-dev"),
            ["ENABLE_GRACEFUL_SHUTDOWN"] = "true"
        };
        var settings = ReadSettings(project);
        foreach (var pair in settings.AsEnumerable())
        {
            if (pair.Key.EndsWith(":BaseUrl", StringComparison.OrdinalIgnoreCase) || pair.Key.EndsWith(":ServiceUrl", StringComparison.OrdinalIgnoreCase))
            {
                app.WithEnvironment(pair.Key.Replace(":", "__"), "http://127.0.0.1:9");
            }
        }
        foreach (var pair in environment)
        {
            app.WithEnvironment(pair.Key, pair.Value);
        }
        foreach (var secret in settings.GetSection("AwsCredentialManager:secrets").GetChildren())
        {
            app.WithEnvironment($"AwsCredentialManager__secrets__{secret.Key}", $"{_secretPrefix}/{secret.Key}");
        }
        foreach (var queue in settings.GetSection("QueueManager:queues").GetChildren())
        {
            var prefix = $"QueueManager__queues__{queue.Key}__Configuration";
            app.WithEnvironment($"{prefix}__ServiceUrl", _awsEndpoint)
                .WithEnvironment($"{prefix}__QueueUrl", QueueUrl(_queues[queue["Id"]!]))
                .WithEnvironment($"{prefix}__Region", Region);
            if (WorkerQueues.ContainsKey(queue["Id"]!))
            {
                // WorkerApp's idle read ignores shutdown cancellation. Keep it below DCP's stop grace period.
                app.WithEnvironment($"{prefix}__PoolingMaxTimeout", "1");
            }
        }
        if (loki)
        {
            app.WithEnvironment("Serilog__Using__0", "Serilog.Sinks.Grafana.Loki")
                .WithEnvironment("Serilog__WriteTo__0__Name", "GrafanaLoki")
                .WithEnvironment("Serilog__WriteTo__0__Args__uri", "http://127.0.0.1:3100")
                .WithEnvironment("Serilog__WriteTo__0__Args__labels__0__key", "service_name")
                .WithEnvironment("Serilog__WriteTo__0__Args__labels__0__value", app.Resource.Name)
                .WithEnvironment("Serilog__WriteTo__0__Args__labels__1__key", "db")
                .WithEnvironment("Serilog__WriteTo__0__Args__labels__1__value", DatabaseName);
        }
        if (OtlpTarget == "lgtm")
        {
            const string endpoint = "http://127.0.0.1:4317";
            app.WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint)
                .WithEnvironment("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc")
                .WithEnvironment("OpenTelemetry__Endpoint", endpoint);
        }
        else
        {
            app.WithOtlpExporter(OtlpProtocol.Grpc).WithEnvironment(context =>
            {
                if (context.EnvironmentVariables.TryGetValue("OTEL_EXPORTER_OTLP_ENDPOINT", out var endpoint))
                {
                    context.EnvironmentVariables["OpenTelemetry__Endpoint"] = endpoint;
                }
            });
        }
    }

    public void ConfigureTlo(IResourceBuilder<ProjectResource> app)
    {
        Configure(app, Path.Combine(Backend, "src/WebApi"), loki: false);
        var environment = new Dictionary<string, string>
        {
            ["AwsCredentialManager__Enabled"] = "false", ["FeatureFlags__emsmc_identity_verification"] = "true",
            ["Tlo__Mode"] = "Real", ["Tlo__RealEnabled"] = "true", ["Tlo__Endpoint"] = "http://127.0.0.1:5090/TLOWebService.asmx",
            ["Tlo__Credentials__Username"] = "local-synthetic", ["Tlo__Credentials__Password"] = "local-synthetic",
            ["Tlo__Certificate__PfxBase64"] = "", ["Tlo__Certificate__Path"] = "", ["Tlo__Certificate__Password"] = "",
            ["Tlo__RawXmlStorage__Enabled"] = "true", ["Tlo__RawXmlStorage__BucketName"] = "emsmart2-dev",
            ["Tlo__RawXmlStorage__Prefix"] = $"{_queuePrefix}tlo/raw-xml",
            ["AwsMessaging__PeopleSearchRequestQueueUrl"] = QueueUrl(_queues["identity-verification-request-queue"]),
            ["AwsMessaging__PeopleSearchCompletedQueueUrl"] = QueueUrl(_queuePrefix + "emsmart2-identity-verification-dev"),
            ["SqsPolling__WaitTimeSeconds"] = "1", ["SqsPolling__VisibilityTimeoutSeconds"] = "30",
            ["PeopleSearch__Dedupe__ResultReuseWindowDays"] = "0"
        };
        foreach (var pair in environment)
        {
            app.WithEnvironment(pair.Key, pair.Value);
        }
        app.WithEnvironment(context =>
        {
            if (context.EnvironmentVariables.TryGetValue("OTEL_EXPORTER_OTLP_ENDPOINT", out var endpoint))
            {
                context.EnvironmentVariables["Observability__OtlpEndpoint"] = endpoint;
            }
        });
    }

    // Relative paths resolve against the backend worktree first, then the tooling checkout.
    private static string ResolvePath(string path, string backend, string toolingRoot)
    {
        var fromBackend = Path.GetFullPath(path, backend);
        if (Path.IsPathRooted(path) || Path.Exists(fromBackend))
        {
            return fromBackend;
        }
        var fromTooling = Path.GetFullPath(path, toolingRoot);
        return Path.Exists(fromTooling) ? fromTooling : fromBackend;
    }

    private string QueueUrl(string name) => RealAws
        ? $"https://sqs.{Region}.amazonaws.com/{_account}/{name}"
        : $"{_awsEndpoint}/{_account}/{name}";

    private static IConfigurationRoot ReadLocalSettings(string root) => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(root, "dev.local.json"), optional: true)
        .Build();

    private static IConfigurationRoot ReadSettings(string project) => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(project, "appsettings.json"), optional: true)
        .AddJsonFile(Path.Combine(project, "appsettings.Development.json"), optional: true)
        .Build();
}
