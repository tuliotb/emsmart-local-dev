using System.Text.Json;
using EMSmart.Seeder.Models;
using EMSmart.Seeder.Reporting;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.IntegrationTests;

public class ReportWriterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteJsonReportAsync_WritesCamelCaseReportWithGeneratedKeys(bool dryRun)
    {
        var report = new SeedRunReport
        {
            ScenarioName = "credit-posting",
            RecipeName = "credit-posting-default",
            Mode = "Upsert",
            FakerSeed = 12345,
            Tenant = "EMS|MC",
            TargetDatabase = "Host=localhost, Database=ems-dev, Username=postgres",
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            DurationMs = 10,
            EntityCounts = new Dictionary<string, int> { ["Encounter"] = 1 },
            GeneratedKeys = new List<string> { "Encounter.EncounterNumber=26-E152943" },
            Metrics = new Dictionary<string, int>
            {
                ["EncountersRequested"] = 1,
                ["EncountersCreated"] = 1,
                ["EncountersReused"] = 0
            },
            Succeeded = true,
            DryRun = dryRun,
            RolledBack = dryRun,
            Warnings = new List<string> { "test warning" }
        };

        var path = await ReportWriter.WriteJsonReportAsync(report);

        try
        {
            Assert.True(File.Exists(path));
            var json = await File.ReadAllTextAsync(path);
            Assert.Contains("\"scenarioName\"", json);
            Assert.Contains("\"generatedKeys\"", json);
            Assert.Contains("\"metrics\"", json);
            Assert.Contains("26-E152943", json);

            using var document = JsonDocument.Parse(json);
            Assert.True(document.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal(!dryRun, document.RootElement.GetProperty("persisted").GetBoolean());
            Assert.Equal(1, document.RootElement.GetProperty("metrics").GetProperty("EncountersCreated").GetInt32());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task WriteJsonReportAsync_DoesNotOverwriteReportWithIdenticalTimestamp()
    {
        var timestamp = DateTime.UtcNow;
        var report = new SeedRunReport
        {
            ScenarioName = "collision-test",
            Mode = "Upsert",
            FakerSeed = 1,
            Tenant = "EMS|MC",
            TargetDatabase = "local-test",
            StartedAt = timestamp,
            CompletedAt = timestamp,
            Succeeded = true
        };

        var firstPath = await ReportWriter.WriteJsonReportAsync(report);
        var secondPath = await ReportWriter.WriteJsonReportAsync(report);
        try
        {
            Assert.NotEqual(firstPath, secondPath);
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }
}