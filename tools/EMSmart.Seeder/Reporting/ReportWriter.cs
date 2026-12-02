using System.Text.Json;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.Reporting;

/// <summary>
/// Writes seed run reports as JSON files under artifacts/seeder-runs/.
/// Also provides console summary output.
/// </summary>
internal static class ReportWriter
{
    private static readonly string ReportsDir = Path.Combine("artifacts", "seeder-runs");

    /// <summary>
    /// Writes a JSON report file and returns the file path.
    /// Creates the output directory if it doesn't exist.
    /// </summary>
    public static async Task<string> WriteJsonReportAsync(SeedRunReport report)
    {
        Directory.CreateDirectory(ReportsDir);

        var timestamp = report.StartedAt.ToString("yyyyMMdd-HHmmss-fff");
        var scenarioSlug = SanitizeFileName(report.ScenarioName);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        var json = JsonSerializer.Serialize(report, options);
        for (var suffix = 0; ; suffix++)
        {
            var collisionSuffix = suffix == 0 ? string.Empty : $"-{suffix}";
            var fileName = $"{timestamp}-{scenarioSlug}{collisionSuffix}.json";
            var filePath = Path.Combine(ReportsDir, fileName);
            try
            {
                await using var stream = new FileStream(
                    filePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    useAsync: true);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(json);
                return filePath;
            }
            catch (IOException) when (File.Exists(filePath))
            {
                // A report with the same timestamp already exists; retry with a suffix.
            }
        }
    }

    /// <summary>
    /// Prints a formatted console summary for the run.
    /// </summary>
    public static void PrintConsoleSummary(SeedRunReport report, string? reportFilePath = null)
    {
        Console.WriteLine();
        Console.WriteLine(new string('=', 60));
        Console.WriteLine("  SEED RUN REPORT");
        Console.WriteLine(new string('=', 60));
        Console.WriteLine($"  Scenario:     {report.ScenarioName}");
        Console.WriteLine($"  Recipe:       {report.RecipeName ?? "(none)"}");
        Console.WriteLine($"  Mode:         {report.Mode}");
        Console.WriteLine($"  Seed:         {report.FakerSeed}");
        Console.WriteLine($"  Tenant:       {report.Tenant}");
        Console.WriteLine($"  Target DB:    {report.TargetDatabase}");
        Console.WriteLine($"  Started:      {report.StartedAt:O}");
        Console.WriteLine($"  Duration:     {report.DurationMs}ms");

        if (report.DryRun)
        {
            Console.WriteLine("  Dry run:      database changes rolled back");
        }

        if (report.Entities.Encounters.Count > 0)
        {
            var inserted = report.DryRun ? "would be inserted" : "inserted";
            Console.WriteLine($"  Encounters:   {report.Inserted} {inserted}, {report.Reused} reused");
        }

        if (report.Created.Count > 0)
        {
            Console.WriteLine(report.DryRun ? "  Rows that would be inserted:" : "  Rows inserted:");
            foreach (var kvp in report.Created.OrderBy(e => e.Key))
            {
                Console.WriteLine($"    {kvp.Key}: {kvp.Value}");
            }
        }

        if (report.Metrics.Count > 0)
        {
            Console.WriteLine("  Metrics:");
            foreach (var metric in report.Metrics.OrderBy(metric => metric.Key))
            {
                Console.WriteLine($"    {metric.Key}: {metric.Value}");
            }
        }

        if (report.GeneratedKeys.Count > 0)
        {
            Console.WriteLine(report.DryRun ? "  Preview keys:" : "  Generated keys:");
            foreach (var key in report.GeneratedKeys.Take(25))
            {
                Console.WriteLine($"    {key}");
            }

            if (report.GeneratedKeys.Count > 25)
            {
                Console.WriteLine($"    ... {report.GeneratedKeys.Count - 25} more in JSON report");
            }
        }

        Console.WriteLine($"  Status:       {(report.Succeeded ? "✅ SUCCESS" : "❌ FAILED")}");

        if (report.ErrorMessage != null)
        {
            Console.WriteLine($"  Error:");
            Console.WriteLine($"    {report.ErrorMessage.Replace("\n", "\n    ")}");
        }

        if (report.Warnings.Count > 0)
        {
            Console.WriteLine($"  Warnings ({report.Warnings.Count}):");
            foreach (var w in report.Warnings)
            {
                Console.WriteLine($"    ⚠️  {w}");
            }
        }

        if (reportFilePath != null)
        {
            Console.WriteLine($"  Report:       {reportFilePath}");
        }

        Console.WriteLine(new string('=', 60));
        Console.WriteLine();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return sanitized.Trim().ToLowerInvariant().Replace(" ", "-");
    }
}