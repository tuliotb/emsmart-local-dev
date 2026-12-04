using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
{
    Args = args,
    DashboardApplicationName = "EMSMC | Aspire"
});
var settings = new EmsmartSettings(builder.Configuration, builder.AppHostDirectory);
var toolingRoot = Path.GetFullPath("../../..", builder.AppHostDirectory);

IResourceBuilder<IResourceWithConnectionString> database;
if (settings.ExternalDatabase)
{
    database = builder.AddConnectionString("database");
}
else
{
    var postgres = builder.AddPostgres("postgres", password: builder.AddParameter("postgres-password", secret: true), port: 5433)
        .WithImageTag("16.2-bookworm")
        .WithContainerName("local-development-db-1")
        .WithDataVolume("local-development_db")
        .WithEndpoint("tcp", endpoint => endpoint.IsProxied = false)
        .WithLifetime(ContainerLifetime.Persistent);
    database = postgres.AddDatabase("database", settings.DatabaseName);
    if (!settings.ApiOnly)
    {
        postgres.WithPgAdmin(ui => ui.WithImageTag("9.18.0").WithHostPort(5050).WithParentRelationship(postgres));
    }
}

// Match the existing shared Redis, which uses plain TCP without a password.
#pragma warning disable ASPIRECERTIFICATES001
var cache = builder.AddRedis("cache", port: 6379)
    .WithPassword(null)
    .WithoutHttpsCertificate()
    .WithImageTag("latest")
    .WithContainerName("local-development-cache-1")
    .WithDataVolume("local-development_cache")
    .WithEndpoint("tcp", endpoint => endpoint.IsProxied = false)
    .WithLifetime(ContainerLifetime.Persistent);
if (!settings.ApiOnly)
{
    cache.WithRedisInsight(ui => ui.WithHostPort(5540)
        .WithoutHttpsCertificate()
        .WithParentRelationship(cache)
        .WithHttpHealthCheck("/api/health/"));
}
#pragma warning restore ASPIRECERTIFICATES001

IResourceBuilder<IResource> aws;
if (settings.RealAws)
{
    aws = builder.AddExternalService("aws", $"https://sqs.{settings.Region}.amazonaws.com");
}
else
{
    var floci = builder.AddContainer("floci", "floci/floci", "2.1.0")
        .WithContainerName("local-development-aws-1")
        .WithHttpEndpoint(port: 4566, targetPort: 4566, isProxied: false)
        .WithEnvironment("FLOCI_BASE_URL", "http://127.0.0.1:4566")
        .WithEnvironment("FLOCI_STORAGE_MODE", "persistent")
        .WithEnvironment("FLOCI_STORAGE_PERSISTENT_PATH", "/app/data")
        .WithVolume("local-development_aws", "/app/data")
        .WithLifetime(ContainerLifetime.Persistent);
    if (settings.MountDockerSocket)
    {
        var dockerHost = Environment.GetEnvironmentVariable("DOCKER_HOST");
        var dockerSocket = dockerHost?.StartsWith("unix://", StringComparison.Ordinal) == true
            ? dockerHost["unix://".Length..]
            : "/var/run/docker.sock";
        floci.WithBindMount(dockerSocket, "/var/run/docker.sock");
    }
    aws = floci;
}

if (!settings.ApiOnly)
{
    builder.AddContainer("grafana", "grafana/otel-lgtm", "0.19.1")
        .WithContainerName("local-development-otel-1")
        .WithHttpEndpoint(port: 3000, targetPort: 3000, isProxied: false)
        .WithEndpoint(port: 3100, targetPort: 3100, name: "loki", scheme: "http", isProxied: false)
        .WithEndpoint(port: 4317, targetPort: 4317, name: "otlp-grpc", isProxied: false)
        .WithEndpoint(port: 4318, targetPort: 4318, name: "otlp-http", scheme: "http", isProxied: false)
        .WithVolume("local-development_otel", "/data")
        .WithBindMount("../grafana/provisioning/dashboards/emsmart.yaml", "/otel-lgtm/grafana/conf/provisioning/dashboards/emsmart.yaml", isReadOnly: true)
        .WithBindMount("../grafana/dashboards", "/otel-lgtm/emsmart-dashboards", isReadOnly: true)
        .WithLifetime(ContainerLifetime.Persistent)
        .WithHttpHealthCheck("/api/health");
}

// EMSmart2.0/global.json pins .NET 8 SDK, which lacks the .NET 10 ComputeRunArguments MSBuild target used by AddDotnetProject.
#pragma warning disable CS0618
IResourceBuilder<ProjectResource> AddApp(string name, string relativeProject, int? port = null)
{
    var path = Path.Combine(settings.Backend, relativeProject);
    var app = builder.AddProject(name, path, options =>
    {
        options.ExcludeLaunchProfile = true;
        options.ExcludeKestrelEndpoints = true;
    });
    settings.Configure(app, Path.GetDirectoryName(path)!);
    app.WithReference(database, "DefaultConnection")
        .WaitFor(database)
        .WaitFor(cache)
        .WaitFor(aws)
        .WithReferenceRelationship(cache)
        .WithReferenceRelationship(aws);
    if (port is int httpPort)
    {
        app.WithHttpEndpoint(port: httpPort, targetPort: httpPort, isProxied: false)
            .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
            .WithEnvironment("ASPNETCORE_URLS", "http://127.0.0.1:" + httpPort)
            .WithHttpHealthCheck("/_health/ready");
    }
    return app;
}

var api = AddApp("api", "src/WebApi/WebAPI.csproj", 5001);
// Billing Rules V2 is E2's in-repo worker under src/BillingRules, not the retired external repo.
// Wait for api so WebAPI and BillingRules.WorkerApp do not run MSBuild concurrently on shared Application/Infrastructure outputs.
IResourceBuilder<ProjectResource>? billingRulesWorker = !settings.ApiOnly && settings.IncludeBillingRules
    ? AddApp("billing-rules-worker", "src/BillingRules/BillingRules.WorkerApp/BillingRules.WorkerApp.csproj", 5002)
        .WaitFor(api)
    : null;

if (!settings.RealAws)
{
    var auditInbox = builder.AddDotnetProject("audit-inbox", Path.Combine(toolingRoot, "development/audit-inbox/AuditInbox.csproj"), options =>
        {
            options.ExcludeLaunchProfile = true;
            options.ExcludeKestrelEndpoints = true;
        })
        .WithEnvironment("ASPNETCORE_URLS", "http://127.0.0.1:5088")
        .WithEnvironment("AuditInbox__QueueUrl", settings.AuditQueueUrl)
        .WithEnvironment("AuditInbox__Region", settings.Region)
        .WithHttpEndpoint(port: 5088, targetPort: 5088, isProxied: false)
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health")
        .WaitFor(aws);
    if (settings.ApiOnly)
    {
        api.WaitFor(auditInbox);
    }
}

void AddMigrations(string name, string migrationsProject, string startupProject, string context)
{
    var startup = Path.Combine(settings.Backend, startupProject);
    var migrations = builder.AddExecutable(name, "dotnet", builder.AppHostDirectory,
            "tool", "run", "dotnet-ef", "--", "database", "update",
            "--project", Path.Combine(settings.Backend, migrationsProject),
            "--startup-project", startup, "--context", context);
    settings.Configure(migrations, Path.GetDirectoryName(startup)!, loki: !settings.ApiOnly);
    // The AppHost shell may export SkipMigrations=true for fast app rebuilds; the migrate tools must always compile migrations.
    migrations.WithEnvironment("SkipMigrations", "false");
    migrations.WithReference(database, "DefaultConnection")
        .WaitFor(database)
        .WaitFor(aws)
        .WithExplicitStart()
        .WithParentRelationship(api);
}
AddMigrations("migrate-api", "src/Infrastructure/Infrastructure.csproj", "src/WebApi/WebAPI.csproj", "ApplicationDbContext");

IResourceBuilder<ProjectResource>? workerApp = null;
if (settings.IncludeWorker)
{
    // Wait for api so WebAPI and WorkerApp do not run MSBuild concurrently on shared Application/Infrastructure outputs.
    workerApp = AddApp("worker-app", "src/WorkerApp/WorkerApp.csproj")
        .WithQueuePicker(settings.WorkerQueues, settings.WorkerQueueId)
        .WaitFor(api);
    if (!settings.AutoStartWorker)
    {
        workerApp.WithExplicitStart();
    }
}

if (settings.ApiOnly)
{
    builder.Build().Run();
    return;
}

if (settings.IncludeBillingRules)
{
    AddMigrations("migrate-billing-rules", "src/BillingRules/EMServices.BillingRules.Infrastructure/EMServices.BillingRules.Infrastructure.csproj",
        "src/BillingRules/BillingRules.WebApi/BillingRules.WebApi.csproj", "BillingRulesDbContext");
}

// Only import the message and message-control settings, not a profile's remote credentials.
using var launchSettings = JsonDocument.Parse(File.ReadAllText(Path.Combine(settings.Backend, "src/WorkerApp/Properties/launchSettings.json")));
foreach (var profile in launchSettings.RootElement.GetProperty("profiles").EnumerateObject())
{
    if (!profile.Value.TryGetProperty("environmentVariables", out var environment)
        || !environment.TryGetProperty("JOB_MESSAGE", out var message))
    {
        continue;
    }
    var name = Regex.Replace(profile.Name.Replace("WorkerApp - ", "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    var job = AddApp("message-" + name, "src/WorkerApp/WorkerApp.csproj")
        .WithMessageEditor(message.GetString()!)
        .WithExplicitStart()
        .WithParentRelationship(workerApp!);
    if (environment.TryGetProperty("MessageControl__SkipMessageControl", out var skip))
    {
        job.WithEnvironment("MessageControl__SkipMessageControl", skip.GetString());
    }
}

var seederDirectory = Path.Combine(toolingRoot, "tools/EMSmart.Seeder");
IResourceBuilder<ProjectResource> AddSeeder(string name, params string[] arguments) =>
    builder.AddProject(name, Path.Combine(seederDirectory, "EMSmart.Seeder.csproj"), options =>
        {
            options.ExcludeLaunchProfile = true;
            options.ExcludeKestrelEndpoints = true;
        })
        .WithArgs(arguments)
        .WithEnvironment("EmsmartBackendRoot", settings.Backend)
        .WithEnvironment("DOTNET_ROLL_FORWARD", "LatestPatch")
        .WithEnvironment("EMSEEDER_CONNECTION", database.Resource.ConnectionStringExpression)
        .WaitFor(database)
        .WithExplicitStart();

var seeder = AddSeeder("seeder", "list");
if (settings.IncludeBillingRules)
{
    var billingRulesSeedProject = Path.Combine(settings.Backend, "src/BillingRules/BillingRules.WebApi/BillingRules.WebApi.csproj");
    var seedBillingRulesMetadata = builder.AddProject("seed-billing-rules-metadata", billingRulesSeedProject, options =>
        {
            options.ExcludeLaunchProfile = true;
            options.ExcludeKestrelEndpoints = true;
        })
        .WithArgs("--seed-rules");
    settings.Configure(seedBillingRulesMetadata, Path.GetDirectoryName(billingRulesSeedProject)!);
    seedBillingRulesMetadata
        .WithReference(database, "DefaultConnection")
        .WaitFor(database)
        .WithExplicitStart()
        .WithParentRelationship(seeder);
}
AddSeeder("clean-seeded-data", "clean", "--yes")
    .WithParentRelationship(seeder);
var rebuildDatabaseProcess = AddSeeder("rebuild-local-database-process", "rebuild", "--yes")
    .WithHidden();
builder.AddResource(new DatabaseRebuildResource("rebuild-local-database"))
    .WithInitialState(new CustomResourceSnapshot
    {
        ResourceType = "Database rebuild",
        Properties = [],
        State = KnownResourceStates.NotStarted
    })
    .WithParentRelationship(seeder)
    .WithDatabaseRebuild(rebuildDatabaseProcess,
        billingRulesWorker is null ? [api, workerApp!] : [api, billingRulesWorker, workerApp!]);
foreach (var recipe in Directory.EnumerateFiles(Path.Combine(seederDirectory, "Recipes"), "*.json", SearchOption.AllDirectories).Order())
{
    AddSeeder("seed-" + Path.GetFileNameWithoutExtension(recipe), "run", "--recipe", recipe)
        .WithParentRelationship(seeder);
}

if (settings.IncludeFrontend && !string.IsNullOrWhiteSpace(settings.Frontend))
{
    builder.AddExecutable("frontend", "node", settings.Frontend,
            "--max-old-space-size=8192", "node_modules/@angular/cli/bin/ng.js", "serve", "--configuration", "local-full-stack")
        .WithHttpEndpoint(port: 4200, targetPort: 4200, isProxied: false)
        .WithHttpHealthCheck("/")
        .WithReferenceRelationship(api)
        .WaitFor(api);
}

if (settings.IdentityVerification is string identityRoot)
{
    var soap = builder.AddProject("tlo-soap", Path.Combine(identityRoot, "tools/EMSMC.IdentityVerification.FakeSoapApi/EMSMC.IdentityVerification.FakeSoapApi.csproj"), launchProfileName: null)
        .WithHttpEndpoint(port: 5090, targetPort: 5090, isProxied: false)
        .WithEnvironment("ASPNETCORE_URLS", "http://127.0.0.1:5090")
        .WithEnvironment("FakeSoap__PersonSearchResponsePath", "")
        .WithHttpHealthCheck("/");
    var scenarioDirectory = Path.Combine(settings.Backend, "development/local-development/tlo/soap");
    if (Directory.Exists(scenarioDirectory))
    {
        soap.WithEnvironment("FakeSoap__ScenarioDirectory", scenarioDirectory);
    }

    var tlo = builder.AddProject("tlo", Path.Combine(identityRoot, "src/Apps/EMSMC.IdentityVerification.QueueConsumer.Worker/EMSMC.IdentityVerification.QueueConsumer.Worker.csproj"), launchProfileName: null)
        .WithReference(database, "Bronze")
        .WaitFor(database)
        .WaitFor(aws)
        .WaitFor(soap);
    settings.ConfigureTlo(tlo);
}

#pragma warning restore CS0618
builder.Build().Run();
