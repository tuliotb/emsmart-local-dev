using EMSmartApi.Application.Common.Interfaces;
using EMSmartApi.Infrastructure.Persistence;
using EMSmartApi.Infrastructure.Persistence.Interceptors;
using EMSmartCommon.Identity;
using EMSmartCommon.Identity.Identities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace EMSmart.Seeder.Infrastructure;

/// <summary>
/// Creates an ApplicationDbContext in standalone mode (no WebApi, no DI container).
/// Provides the required dependencies manually:
///   - AuditableEntitySaveChangesInterceptor (needs ICurrentIdentityService, IDateTime)
///   - IDbConnectionProvider
/// The interceptor is optional in seed mode (we provide no-op stubs).
/// </summary>
internal static class DbContextFactory
{
    /// <summary>
    /// Builds a ServiceProvider configured with the necessary DbContext dependencies
    /// and the given connection string, then creates an ApplicationDbContext.
    /// </summary>
    public static (ServiceProvider Provider, ApplicationDbContext Context) Create(string connectionString)
    {
        var services = new ServiceCollection();

        // Register configuration with connection string
        var config = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString
        };

        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(config)
            .Build();

        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(configuration);

        // Register hosting environment (Development so DB provider uses connection string directly)
        services.AddSingleton<IHostEnvironment>(new SeederHostEnvironment());

        // Register stubs for required dependencies
        services.AddSingleton<ICurrentIdentityService>(new SeederIdentityService());
        services.AddSingleton<IDateTime>(new SeederDateTimeService());
        services.AddSingleton<IDbConnectionProvider>(new SeederDbConnectionProvider(connectionString));

        // Register the interceptor
        services.AddSingleton<AuditableEntitySaveChangesInterceptor>();

        // Register DbContext
        services.AddDbContext<ApplicationDbContext>((sp, options) =>
        {
            var connectionProvider = sp.GetRequiredService<IDbConnectionProvider>();
            options.UseNpgsql(connectionProvider.GetWriterConnectionString(), npgsqlOptions =>
            {
                npgsqlOptions.CommandTimeout(240);
            });
        });

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

        var provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<ApplicationDbContext>();

        return (provider, context);
    }
}

internal sealed class SeederHostEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "EMSmart.Seeder";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(AppContext.BaseDirectory);
}

internal sealed class SeederIdentityService : ICurrentIdentityService
{
    public bool IsAuthenticated => true;
    public string? UserId => "seeder";
    public string UserSource => "Seeder";
    public string DisplayName => "EMSmart Seeder";
    public System.Security.Claims.ClaimsPrincipal ClaimsPrincipal => Identity.ClaimsPrincipal;
    public IIdentity Identity { get; set; } = new NotAuthenticated();
    public EMSmartCommon.Identity.TokenBuilders.Data.RefreshToken? RefreshToken => null;

    public Task<bool> Can(string policy) => Task.FromResult(true);
}

internal sealed class SeederDateTimeService : IDateTime
{
    public DateTime Now => DateTime.Now;
    public DateTime UtcNow => DateTime.UtcNow;
}

internal sealed class SeederDbConnectionProvider : IDbConnectionProvider
{
    private readonly string _connectionString;

    public SeederDbConnectionProvider(string connectionString)
    {
        _connectionString = connectionString;
    }

    public string GetWriterConnectionString() => _connectionString;
    public string GetReaderConnectionString() => _connectionString;
}