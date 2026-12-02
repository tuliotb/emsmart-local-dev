using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Scenarios;
using EMSmart.Seeder.Services;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Safety;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EMSmart.Seeder;

/// <summary>Localhost-only web launcher over the same guarded runner used by the CLI.</summary>
internal sealed class WebHost : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly int _port;
    private readonly string _allowedOrigin;
    private readonly string _csrfToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly ScenarioCatalog _catalog;
    private readonly HttpListener _listener = new();
    private CancellationTokenSource? _cts;

    public WebHost(int port, ScenarioCatalog catalog)
    {
        _port = port;
        _allowedOrigin = $"http://127.0.0.1:{port}";
        _catalog = catalog;
        _listener.Prefixes.Add($"{_allowedOrigin}/");
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener.Start();
        Console.WriteLine($"EMSmart Seeder UI: http://127.0.0.1:{_port}");
        Console.WriteLine("Press Ctrl+C to stop.");

        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync().WaitAsync(_cts.Token);
                await HandleRequestAsync(context, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            Stop();
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";

        try
        {
            var path = request.Url?.AbsolutePath.TrimEnd('/') ?? string.Empty;
            switch (path, request.HttpMethod)
            {
                case ("" or "/", "GET"):
                    await ServeStaticFile(response, "index.html", "text/html", cancellationToken);
                    break;
                case ("/app.js", "GET"):
                    await ServeStaticFile(response, "app.js", "application/javascript", cancellationToken);
                    break;
                case ("/styles.css", "GET"):
                    await ServeStaticFile(response, "styles.css", "text/css", cancellationToken);
                    break;
                case ("/api/scenarios", "GET"):
                    await ReturnJson(response, _catalog.List(), cancellationToken);
                    break;
                case ("/api/run", "POST"):
                    await HandleRunRequest(response, request, cancellationToken);
                    break;
                default:
                    response.StatusCode = 404;
                    await WriteResponse(response, "Not Found", cancellationToken);
                    break;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (response.OutputStream.CanWrite)
            {
                response.StatusCode = 500;
                await ReturnJson(response, new { error = ex.Message }, cancellationToken);
            }
        }
        finally
        {
            response.Close();
        }
    }

    private async Task HandleRunRequest(
        HttpListenerResponse response,
        HttpListenerRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsAllowedRunRequest(request, out var rejectionStatus, out var rejectionMessage))
        {
            response.StatusCode = rejectionStatus;
            await ReturnJson(response, new { error = rejectionMessage }, cancellationToken);
            return;
        }

        var totalTimer = Stopwatch.StartNew();
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var runRequest = JsonSerializer.Deserialize<RunRequestDto>(body, JsonOptions);

        if (runRequest is null || string.IsNullOrWhiteSpace(runRequest.Scenario) ||
            string.IsNullOrWhiteSpace(runRequest.ConnectionString))
        {
            response.StatusCode = 400;
            await ReturnJson(response, new { error = "Scenario and connection string are required." }, cancellationToken);
            return;
        }

        var descriptor = _catalog.Describe(runRequest.Scenario);
        if (descriptor is null)
        {
            response.StatusCode = 400;
            await ReturnJson(response, new { error = $"Unknown scenario '{runRequest.Scenario}'." }, cancellationToken);
            return;
        }

        var modeText = runRequest.Mode ?? "upsert";
        var normalizedMode = modeText.Equals("reset-scenario", StringComparison.OrdinalIgnoreCase)
            ? nameof(SeedRunMode.ResetScenario)
            : modeText;
        if (!Enum.TryParse<SeedRunMode>(normalizedMode, true, out var mode) ||
            !descriptor.SupportedModes.Contains(mode.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            response.StatusCode = 400;
            await ReturnJson(response, new
            {
                error = $"Invalid mode '{modeText}'. Supported modes: {string.Join(", ", descriptor.SupportedModes)}."
            }, cancellationToken);
            return;
        }

        var rawParameters = runRequest.Parameters ?? new Dictionary<string, object?>();
        if (!SeedScenarioParameterValidator.TryValidate(
                descriptor,
                rawParameters,
                out var parameters,
                out var parameterError))
        {
            response.StatusCode = 400;
            await ReturnJson(response, new { error = parameterError }, cancellationToken);
            return;
        }

        if (mode == SeedRunMode.ResetScenario && runRequest.ConfirmReset != true)
        {
            response.StatusCode = 400;
            await ReturnJson(response, new { error = "ResetScenario requires explicit confirmation." }, cancellationToken);
            return;
        }

        DatabaseGuard.Check(runRequest.ConnectionString);
        var targetDatabase = DatabaseGuard.FormatForDisplay(runRequest.ConnectionString);
        var migrationTimer = new Stopwatch();
        var scenarioTimer = new Stopwatch();
        var (provider, dbContext) = DbContextFactory.Create(runRequest.ConnectionString);

        try
        {
            var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
            }
            await SeedTargetDatabaseGuard.ValidateConnectedAsync(connection, cancellationToken);

            migrationTimer.Start();
            await SeedMigrations.EnsureAsync(dbContext, cancellationToken);
            migrationTimer.Stop();
            connection.ReloadTypes();

            var fakerSeed = runRequest.FakerSeed ?? 12345;
            var builderContext = new BuilderContext(dbContext, fakerSeed, cancellationToken);
            var seedContext = new SeedRunContext(
                builderContext,
                fakerSeed,
                runRequest.Tenant ?? "EMS|MC",
                mode,
                Guid.NewGuid().ToString("N"),
                parameters,
                allowDestructiveOperations: mode == SeedRunMode.ResetScenario && runRequest.ConfirmReset == true);
            var runner = new SeedScenarioRunner(new SeedScenarioRegistry(builderContext));

            scenarioTimer.Start();
            var report = await runner.RunAsync(runRequest.Scenario, seedContext, cancellationToken);
            scenarioTimer.Stop();
            totalTimer.Stop();

            report = report with { TargetDatabase = targetDatabase };
            var reportPath = await ReportWriter.WriteJsonReportAsync(report);
            ReportWriter.PrintConsoleSummary(report, reportPath);

            await ReturnJson(response, new
            {
                succeeded = report.Succeeded,
                scenario = report.ScenarioName,
                mode = report.Mode,
                migrationDurationMs = migrationTimer.ElapsedMilliseconds,
                scenarioDurationMs = scenarioTimer.ElapsedMilliseconds,
                totalDurationMs = totalTimer.ElapsedMilliseconds,
                errorMessage = report.ErrorMessage,
                warnings = report.Warnings,
                targetDatabase,
                reportPath
            }, cancellationToken);
        }
        finally
        {
            await dbContext.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private bool IsAllowedRunRequest(
        HttpListenerRequest request,
        out int rejectionStatus,
        out string rejectionMessage)
    {
        var mediaType = request.ContentType?.Split(';', 2)[0].Trim();
        if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            rejectionStatus = (int)HttpStatusCode.UnsupportedMediaType;
            rejectionMessage = "Content-Type must be application/json.";
            return false;
        }

        if (!string.Equals(request.Headers["Origin"], _allowedOrigin, StringComparison.Ordinal))
        {
            rejectionStatus = (int)HttpStatusCode.Forbidden;
            rejectionMessage = "The request origin is not allowed.";
            return false;
        }

        var suppliedToken = request.Headers["X-EMSmart-CSRF-Token"];
        if (suppliedToken is null || !FixedTimeEquals(suppliedToken, _csrfToken))
        {
            rejectionStatus = (int)HttpStatusCode.Forbidden;
            rejectionMessage = "The request token is invalid.";
            return false;
        }

        rejectionStatus = (int)HttpStatusCode.OK;
        rejectionMessage = string.Empty;
        return true;
    }

    private static bool FixedTimeEquals(string supplied, string expected)
    {
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return suppliedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
    }

    private static async Task ReturnJson(
        HttpListenerResponse response,
        object data,
        CancellationToken cancellationToken)
    {
        response.ContentType = "application/json";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
    }

    private static async Task WriteResponse(
        HttpListenerResponse response,
        string text,
        CancellationToken cancellationToken)
    {
        response.ContentType = "text/plain";
        var bytes = Encoding.UTF8.GetBytes(text);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
    }

    private async Task ServeStaticFile(
        HttpListenerResponse response,
        string fileName,
        string contentType,
        CancellationToken cancellationToken)
    {
        var outputPath = Path.Combine(AppContext.BaseDirectory, "web", fileName);
        var toolingRoot = SeederPaths.FindToolingRoot();
        var sourcePath = Path.Combine(toolingRoot ?? Directory.GetCurrentDirectory(), "tools", "EMSmart.Seeder", "web", fileName);
        var path = File.Exists(outputPath) ? outputPath : sourcePath;
        if (!File.Exists(path))
        {
            response.StatusCode = 404;
            await WriteResponse(response, $"Not Found: {fileName}", cancellationToken);
            return;
        }

        response.ContentType = contentType;
        byte[] bytes;
        if (fileName == "index.html")
        {
            var html = await File.ReadAllTextAsync(path, cancellationToken);
            bytes = Encoding.UTF8.GetBytes(html.Replace("__CSRF_TOKEN__", _csrfToken, StringComparison.Ordinal));
        }
        else
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        }

        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
    }

    public void Stop()
    {
        try
        {
            _listener.Stop();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        Stop();
        _listener.Close();
        _cts?.Cancel();
        _cts?.Dispose();
    }

    private sealed record RunRequestDto(
        string? Scenario,
        string? ConnectionString,
        int? FakerSeed,
        string? Tenant,
        string? Mode,
        Dictionary<string, object?>? Parameters,
        bool? ConfirmReset);
}