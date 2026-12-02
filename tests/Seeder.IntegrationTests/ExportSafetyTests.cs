using System.Diagnostics;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class ExportSafetyTests
{
    [Fact]
    public async Task Exporter_ExposesNoProductionOrScanBypassFlags()
    {
        var result = await RunAsync("python3", "tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py", "--help");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("allow-production", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("skip-row-scan", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("prod")]
    [InlineData("production")]
    [InlineData("preprod")]
    [InlineData("qa")]
    public async Task Exporter_RejectsEveryEnvironmentExceptDevAndStage(string environment)
    {
        var result = await RunAsync("python3", "tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py", "--source-environment", environment, "--dry-run");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("must be dev or stage", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("dev")]
    [InlineData("stage")]
    public async Task Exporter_DryRunAcceptsReviewedNonProductionEnvironments(string environment)
    {
        var result = await RunAsync("python3", "tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py", "--source-environment", environment, "--dry-run");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Dry run only", result.Output);
    }

    [Fact]
    public async Task Exporter_PreservesRelationalIdsAndRejectsSensitiveValues()
    {
        const string verification = """
            import importlib.util
            spec = importlib.util.spec_from_file_location('exporter', 'tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py')
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            row = module.prepare_export_row('public.child', 1, ['id', 'parent_id', 'name'], (17, 4, 'safe value'))
            assert row == {'id': 17, 'parent_id': 4, 'name': 'safe value'}
            for value in ('engineer@example.com', '123-45-6789', '123456789', 123456789, '(612) 555-1212', '6125551212', 6125551212, '16125551212'):
                try:
                    module.prepare_export_row('public.lookup', 1, ['value'], (value,))
                except ValueError:
                    pass
                else:
                    raise AssertionError(f'sensitive value was accepted: {value}')
            for value in (
                {'contact': {'ssn': '123456789'}},
                {'contacts': [{'details': {'phone': 6125551212}}]},
                ['safe', {'nested': ['engineer@example.com']}],
            ):
                try:
                    module.prepare_export_row('public.lookup', 1, ['settings'], (value,))
                except ValueError:
                    pass
                else:
                    raise AssertionError(f'nested sensitive value was accepted: {value}')
            assert module.find_sensitive_value('reference-code-123456') is None
            assert module.find_sensitive_value({'codes': ['HCPCS123456', 123456]}) is None
            """;
        var result = await RunAsync("python3", "-c", verification);

        Assert.True(result.ExitCode == 0, result.Error);
    }

    [Fact]
    public async Task Exporter_ConfinesOutputAndVerifiesConnectedIdentityAndReadOnlyTransaction()
    {
        const string verification = """
            import importlib.util
            from pathlib import Path
            spec = importlib.util.spec_from_file_location('exporter', 'tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py')
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)

            assert module.validate_output_dir(str(module.EXPORT_STAGING_ROOT)) == module.EXPORT_STAGING_ROOT
            for unsafe in (Path.cwd(), module.EXPORT_STAGING_ROOT.parent / 'local-default-v1', Path('/tmp/export')):
                try:
                    module.validate_output_dir(str(unsafe))
                except ValueError:
                    pass
                else:
                    raise AssertionError(f'unsafe output accepted: {unsafe}')

            class Cursor:
                def __init__(self, row): self.row = row
                def __enter__(self): return self
                def __exit__(self, *args): pass
                def execute(self, sql): pass
                def fetchone(self): return self.row
            class Connection:
                def __init__(self, row): self.row = row; self.rolled_back = False
                def rollback(self): self.rolled_back = True
                def cursor(self): return Cursor(self.row)

            safe = Connection(('emsmart-stage', '10.0.0.1', 5432, 'on'))
            identity = module.begin_read_only_transaction_and_validate_target(safe, 'stage')
            assert safe.rolled_back and identity['transactionReadOnly'] is True
            for row in (('emsmart-production', '10.0.0.1', 5432, 'on'), ('emsmart', '10.0.0.1', 5432, 'on'), ('emsmart-dev', '10.0.0.1', 5432, 'off')):
                try:
                    module.begin_read_only_transaction_and_validate_target(Connection(row), 'dev')
                except ValueError:
                    pass
                else:
                    raise AssertionError(f'unsafe connected target accepted: {row}')
            """;

        var result = await RunAsync("python3", "-c", verification);

        Assert.True(result.ExitCode == 0, result.Error);
    }

    [Fact]
    public async Task StageCurrentExportDirectory_HasNoTrackedFiles()
    {
        var result = await RunAsync("git", "ls-files", "--", "tools/EMSmart.Seeder/reference-data/stage-current");

        Assert.Equal(0, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.Output), $"Raw stage export files must not be tracked:{Environment.NewLine}{result.Output}");
    }

    [Fact]
    public void SeederProject_PublishesOnlyCuratedReferenceDataGlobs()
    {
        var project = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "tools", "EMSmart.Seeder", "EMSmart.Seeder.csproj"));

        Assert.Contains("reference-data/profiles/**/*.json;reference-data/local-default-v1/**/*.json", project, StringComparison.Ordinal);
        Assert.DoesNotContain("reference-data/**/*.json", project, StringComparison.Ordinal);
        Assert.DoesNotContain("stage-current", project, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<ProcessResult> RunAsync(string fileName, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = FindRepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new ProcessResult(process.ExitCode, await outputTask, await errorTask);
    }

    private static string FindRepositoryRoot() =>
        SeederPaths.FindToolingRoot() ?? throw new DirectoryNotFoundException("Could not find the tooling checkout.");

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}