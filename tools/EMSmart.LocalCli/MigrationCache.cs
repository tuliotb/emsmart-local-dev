using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace EMSmart.LocalCli;

internal sealed class MigrationCache(ProcessRunner processes, string backend, string toolingRoot, ConsoleOutput output)
{
    internal const string E2Migrations = "src/Infrastructure/Persistence/Migrations";
    internal const string BrMigrations = "src/BillingRules/EMServices.BillingRules.Infrastructure/Migrations";
    private const string StartupE2 = "src/WebApi/WebAPI.csproj";
    private const string StartupBr = "src/BillingRules/BillingRules.WebApi/BillingRules.WebApi.csproj";
    private const string InfrastructureE2 = "src/Infrastructure/Infrastructure.csproj";
    private const string InfrastructureBr = "src/BillingRules/EMServices.BillingRules.Infrastructure/EMServices.BillingRules.Infrastructure.csproj";
    private readonly string _cache = DefaultDirectory();

    internal static string DefaultDirectory() => SelectDirectory(Environment.GetEnvironmentVariable("E2_CACHE_DIR"),
        OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string SelectDirectory(string? cacheOverride, bool windows, string localAppData, string home) =>
        !string.IsNullOrEmpty(cacheOverride) ? Path.GetFullPath(cacheOverride) :
        Path.Combine(windows ? localAppData : Path.Combine(home, ".cache"), "emsmart-local", "migrations");

    internal static string ShortHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12].ToLowerInvariant();

    internal static Dictionary<string, string> Hashes(string backend) => new()
    {
        ["e2"] = HashDirectory(Path.Combine(backend, E2Migrations), ".cs"),
        ["br"] = HashDirectory(Path.Combine(backend, BrMigrations), ".cs", ".sql")
    };

    private static string HashDirectory(string root, params string[] extensions) =>
        HashFiles(Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => extensions.Contains(Path.GetExtension(path)))
                .Select(path => (Path.GetRelativePath(root, path), path))
            : []);

    internal static string HashFiles(IEnumerable<(string RelativePath, string FullPath)> files)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var sorted = files.Select(file => (Path: file.RelativePath.Replace('\\', '/'), file.FullPath))
            .OrderBy(file => file.Path, StringComparer.Ordinal);
        foreach (var file in sorted)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(file.Path));
            digest.AppendData([0]);
            using var stream = File.OpenRead(file.FullPath);
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                digest.AppendData(buffer.AsSpan(0, read));
            }
            digest.AppendData([0]);
        }
        return Convert.ToHexString(digest.GetHashAndReset())[..12].ToLowerInvariant();
    }

    internal static string TemplateName(IReadOnlyDictionary<string, string> hashes, bool skipBr) =>
        $"emsmart_tpl_{hashes["e2"]}_{(skipBr ? "nobr" : hashes["br"])}";

    internal static string BundleFilename(string kind, bool windows) => $"{kind}-bundle{(windows ? ".exe" : "")}";

    internal static bool BundleReady(string directory, string kind, bool windows)
    {
        if (!File.Exists(Path.Combine(directory, BundleFilename(kind, windows))) ||
            (kind == "br" && !Directory.Exists(Path.Combine(directory, "Migrations", "Sql"))))
        {
            return false;
        }
        var ridFile = Path.Combine(directory, "runtime-identifier");
        return !File.Exists(ridFile) || File.ReadAllText(ridFile) == RuntimeInformation.RuntimeIdentifier;
    }

    private string BundleDirectory(string kind, string digest) => Path.Combine(_cache, $"{kind}-{digest}");

    public bool Ready(string kind, string digest) => BundleReady(BundleDirectory(kind, digest), kind, OperatingSystem.IsWindows());

    public async Task<bool> EnsureAsync(string kind, string digest, bool force, CancellationToken cancellationToken = default)
    {
        if (!force && Ready(kind, digest))
        {
            return false;
        }

        Directory.CreateDirectory(_cache);
        await using var bundleLock = await LockBundleAsync(kind, digest, cancellationToken);
        if (!force && Ready(kind, digest))
        {
            return false;
        }

        var (project, startupProject, context) = kind == "e2"
            ? (InfrastructureE2, StartupE2, "ApplicationDbContext")
            : (InfrastructureBr, StartupBr, "BillingRulesDbContext");
        var startup = Path.Combine(backend, startupProject);
        output.Info($"Building {kind} migration bundle {digest} (one-time per migration set)...");
        var result = await processes.RunAsync(["dotnet", "tool", "restore"], toolingRoot, MigrationsBuildEnvironment, timeoutSeconds: 300);
        if (!result.Ok)
        {
            throw new CliException($"dotnet tool restore failed: {Program.Tail(result.ErrorOutput, 1500)}");
        }
        output.Info($"  [1/2] Compiling {startupProject} with migrations...");
        var compileTimer = Stopwatch.StartNew();
        result = await processes.RunAsync(["dotnet", "build", startup, "--nologo", "-v:q", "-p:SkipMigrations=false"],
            backend, MigrationsBuildEnvironment, timeoutSeconds: 600);
        if (!result.Ok)
        {
            throw new CliException($"Building {startupProject} with migrations failed:\n{Program.Tail(result.Output, 2500)}");
        }
        output.Info($"  [1/2] Compiled {startupProject} in {Program.Seconds(compileTimer)}s.");

        var target = BundleDirectory(kind, digest);
        var staging = target + "-" + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            var bundle = Path.Combine(staging, BundleFilename(kind, OperatingSystem.IsWindows()));
            output.Info($"  [2/2] Packaging self-contained {kind} migration bundle...");
            var bundleTimer = Stopwatch.StartNew();
            result = await processes.RunAsync(["dotnet", "tool", "run", "dotnet-ef", "--", "migrations", "bundle", "--force", "--no-build",
                "--self-contained", "-r", RuntimeInformation.RuntimeIdentifier, "--project", Path.Combine(backend, project),
                "--startup-project", startup, "--context", context, "--output", bundle], toolingRoot, MigrationsBuildEnvironment, timeoutSeconds: 600);
            if (!result.Ok || !File.Exists(bundle))
            {
                throw new CliException($"dotnet-ef bundle failed for {kind}:\n{Program.Tail(result.Output, 2500)}");
            }
            output.Info($"  [2/2] Packaged {kind} migration bundle in {Program.Seconds(bundleTimer)}s.");
            if (kind == "br")
            {
                var source = Path.Combine(backend, BrMigrations, "Sql");
                var destination = Path.Combine(staging, "Migrations", "Sql");
                Directory.CreateDirectory(destination);
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(destination, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy);
                }
            }
            File.WriteAllText(Path.Combine(staging, "runtime-identifier"), RuntimeInformation.RuntimeIdentifier);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
            Directory.Move(staging, target);
            return true;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private async Task<FileStream> LockBundleAsync(string kind, string digest, CancellationToken cancellationToken)
    {
        var lockPath = Path.Combine(_cache, $"{kind}-{digest}.lock");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromMinutes(10))
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (IOException)
            {
                throw new CliException($"Timed out waiting for another {kind} migration bundle build ({digest}).");
            }
        }
    }

    public async Task ApplyAsync(string kind, string digest, string db)
    {
        var directory = BundleDirectory(kind, digest);
        var bundle = Path.Combine(directory, BundleFilename(kind, OperatingSystem.IsWindows()));
        var applyTimer = Stopwatch.StartNew();
        output.Info($"Applying {kind} migrations to {db}...");
        var result = await processes.RunAsync([bundle, "--connection", Postgres.ConnectionString(db)], directory,
            start =>
            {
                DotnetProjects.ConfigureDotnet(start);
                start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
                start.Environment["DOTNET_ENVIRONMENT"] = "Development";
                start.Environment["LocalDevelopment__Enabled"] = "true";
                start.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
                start.Environment["AWS_ACCESS_KEY_ID"] = "test";
                start.Environment["AWS_SECRET_ACCESS_KEY"] = "test";
                start.Environment["AWS_REGION"] = "us-east-1";
                start.Environment["AWS_DEFAULT_REGION"] = "us-east-1";
                start.Environment["AWS_ENDPOINT_URL"] = Floci.Url;
                start.Environment["AWS_PROFILE"] = "";
                start.Environment["ConnectionStrings__DefaultConnection"] = Postgres.ConnectionString(db);
            });
        if (!result.Ok)
        {
            throw new CliException($"{kind} migration bundle failed on {db}:\n{Program.Tail(result.Output, 2500)}");
        }
        output.Info($"Applied {kind} migrations to {db} in {Program.Seconds(applyTimer)}s.");
    }

    private static void MigrationsBuildEnvironment(System.Diagnostics.ProcessStartInfo start)
    {
        DotnetProjects.ConfigureDotnet(start);
        start.Environment["SkipMigrations"] = "false";
    }
}
