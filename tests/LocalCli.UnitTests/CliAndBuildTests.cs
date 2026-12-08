using System.Diagnostics;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class CliAndBuildTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommonFlagsWorkBeforeAndAfterTheCommand(bool before)
    {
        string[] flags = ["--db", "lab", "--backend=checkout with spaces", "--json"];
        var options = CliOptions.Parse(before ? [.. flags, "doctor"] : ["doctor", .. flags]);
        Assert.Equal("lab", options.ExplicitDb);
        Assert.Equal("checkout with spaces", options.Value("--backend"));
        Assert.True(options.Json);
        Assert.Null(CliOptions.Parse(["doctor"]).ExplicitDb);
    }

    [Theory]
    [InlineData(false, "true")]
    [InlineData(true, "false")]
    public void UpUsesWithMigrationsForSkipMigrations(bool withMigrations, string skip)
    {
        string[] args = ["up", "--backend", "other backend", "--db", "lab", "--no-billing-rules"];
        var options = CliOptions.Parse(withMigrations ? [.. args, "--with-migrations"] : args);
        Assert.Equal(skip, Program.SkipMigrations(options));
    }

    [Fact]
    public void UpBuildsExpectedTargets()
    {
        var defaultUp = CliOptions.Parse(["up", "--detach"]);
        Assert.Equal(["api", "audit"], DotnetProjects.UpBuildTargets(defaultUp));

        var noAudit = CliOptions.Parse(["up", "--no-audit", "--detach"]);
        Assert.Equal(["api"], DotnetProjects.UpBuildTargets(noAudit));

        var apiWithWorker = CliOptions.Parse(["up", "--worker-queue", "encounter-import-queue", "--detach"]);
        Assert.Equal(["api", "audit", "worker"], DotnetProjects.UpBuildTargets(apiWithWorker));

        var full = CliOptions.Parse(["up", "--full", "--detach"]);
        Assert.Equal(["api", "audit", "br"], DotnetProjects.UpBuildTargets(full));

        var fullNoBr = CliOptions.Parse(["up", "--full", "--no-billing-rules", "--no-build", "--detach"]);
        Assert.Equal(["api", "audit"], DotnetProjects.UpBuildTargets(fullNoBr));
        Assert.True(fullNoBr.Has("--no-build"));
    }

    [Fact]
    public void UpRejectsBlankWorkerQueue()
    {
        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--worker-queue="]));
    }

    [Theory]
    [InlineData(true, true, "-p:SkipMigrations=false")]
    [InlineData(false, false, "-p:SkipMigrations=true")]
    [InlineData(false, true, "-p:SkipMigrations=true")]
    public void BuildsPassTheRequestedMigrationsAndRestoreFlags(bool withMigrations, bool noRestore, string msbuildFlag)
    {
        var command = DotnetProjects.BuildCommand("test folder/x.csproj", withMigrations, noRestore);
        Assert.Equal(["dotnet", "build", "test folder/x.csproj", "--nologo", "-v:m", msbuildFlag], command[..6]);
        Assert.Equal(noRestore, command.Contains("--no-restore"));
    }

    [Fact]
    public void SmartRestoreUsesAssetsOnlyWhenAsNewAsTheProject()
    {
        using var directory = new TemporaryDirectory();
        var project = directory.Write("test.csproj", "");
        Assert.False(DotnetProjects.CanSkipRestore(project));

        var assets = directory.Write("obj/project.assets.json", "{}");
        File.SetLastWriteTimeUtc(project, DateTime.UnixEpoch.AddDays(1));
        File.SetLastWriteTimeUtc(assets, DateTime.UnixEpoch.AddDays(1));
        Assert.True(DotnetProjects.CanSkipRestore(project));

        File.SetLastWriteTimeUtc(project, DateTime.UnixEpoch.AddDays(2));
        Assert.False(DotnetProjects.CanSkipRestore(project));
    }

    [Fact]
    public void FindsToolingRootWithoutAColocatedBackend()
    {
        using var tooling = new TemporaryDirectory();
        tooling.Write("tools/EMSmart.LocalCli/EMSmart.LocalCli.csproj", "");
        var executable = tooling.Write("tools/EMSmart.LocalCli/bin/Debug/net8.0/e2.dll", "");
        Assert.Equal(tooling.Root, Program.FindToolingRoot(Path.GetDirectoryName(executable)!));
    }

    [Fact]
    public void ConfiguredBackendIsRelativeToToolingAndExplicitBackendWins()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("tooling/dev.local.json", """{"backend":"../configured backend","database":"fixture-local"}""");
        directory.Write("configured backend/src/WebApi/WebAPI.csproj", "");
        directory.Write("override/src/WebApi/WebAPI.csproj", "");
        var tooling = Path.Combine(directory.Root, "tooling");
        var local = Assert.IsType<Program.LocalSettings>(Program.ReadLocalSettings(tooling));
        Assert.Equal("fixture-local", local.Database);
        Assert.Equal(Path.Combine(directory.Root, "configured backend"), Program.ResolveBackend(tooling, null, local.Backend, directory.Root));
        var explicitBackend = Path.Combine(directory.Root, "override");
        Assert.Equal(explicitBackend, Program.ResolveBackend(tooling, explicitBackend, local.Backend, directory.Root));

        // Running from inside a backend worktree auto-detects it before dev.local.json.
        var nestedCwd = Path.Combine(explicitBackend, "src", "WebApi");
        Assert.Equal(explicitBackend, Program.ResolveBackend(tooling, null, local.Backend, nestedCwd));
    }

    [Theory]
    [InlineData("tooling")]
    [InlineData("EMSmart2.0")]
    [InlineData("ems2/master")]
    public void FindsInRepoAndCommonSiblingBackends(string relativeBackend)
    {
        using var directory = new TemporaryDirectory();
        directory.Write($"{relativeBackend}/src/WebApi/WebAPI.csproj", "");
        var tooling = Path.Combine(directory.Root, "tooling");
        Assert.Equal(Path.GetFullPath(Path.Combine(directory.Root, relativeBackend)), Program.ResolveBackend(tooling, null, null, directory.Root));
    }

    [Fact]
    public void MissingBackendExplainsBothWaysToSelectOne()
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<CliException>(() => Program.ResolveBackend(Path.Combine(directory.Root, "tooling"), null, null, directory.Root));
        Assert.Contains("--backend <path>", exception.Message);
        Assert.Contains("dev.local.example.json", exception.Message);
    }

    [Fact]
    public void BuildSummaryDeduplicatesErrorsAndCountsWarnings()
    {
        const string error = "a.cs(1,2): error CS1002: ; expected [p.csproj]";
        var summary = DotnetProjects.ParseBuildOutput($"{error}\n   {error}\n   3 Warning(s)\n   1 Error(s)\n");
        Assert.Equal(error, Assert.Single(summary.Errors));
        Assert.Equal(1, summary.ErrorCount);
        Assert.Equal(3, summary.WarningCount);
    }

    [Fact]
    public void SeederFreshnessIgnoresGeneratedFilesAndMigrationSources()
    {
        using var directory = new TemporaryDirectory();
        Assert.True(DotnetProjects.SeederStale(directory.Root, directory.Root));
        var source = directory.Write("src/Domain/Entity.cs", "class Entity {}");
        var project = directory.Write("tools/EMSmart.Seeder/EMSmart.Seeder.csproj", "");
        var dll = directory.Write(DotnetProjects.SeederDll, "");
        Assert.True(DotnetProjects.SeederStale(directory.Root, directory.Root));
        var stamp = directory.Write(DotnetProjects.SeederStamp, directory.Root);
        var oldest = DateTime.UtcNow.AddDays(-2);
        foreach (var path in new[] { source, project })
        {
            File.SetLastWriteTimeUtc(path, oldest);
        }
        File.SetLastWriteTimeUtc(dll, oldest.AddDays(-1));
        File.SetLastWriteTimeUtc(stamp, oldest.AddDays(1));
        directory.Write("src/Infrastructure/Persistence/Migrations/1_Init.cs", "");
        directory.Write("src/Domain/obj/Entity.g.cs", "");
        Assert.False(DotnetProjects.SeederStale(directory.Root, directory.Root));
        // The Seeder reads scenarios/*.json from the source folder, so a new scenario needs no rebuild.
        directory.Write("tools/EMSmart.Seeder/scenarios/new-scenario.json", """{"key":"new"}""");
        Assert.False(DotnetProjects.SeederStale(directory.Root, directory.Root));
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow);
        Assert.True(DotnetProjects.SeederStale(directory.Root, directory.Root));
    }

    [Fact]
    public void SeederStampTracksExternalBackendAndToolingSources()
    {
        using var tooling = new TemporaryDirectory();
        using var backend = new TemporaryDirectory();
        tooling.Write(DotnetProjects.SeederDll, "");
        var stamp = tooling.Write(DotnetProjects.SeederStamp, backend.Root);
        var source = backend.Write("src/Application/Handler.cs", "class Handler {}");
        var project = tooling.Write(DotnetProjects.BuildTargets["seeder"], "");
        var built = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(project, built.AddMinutes(-1));
        File.SetLastWriteTimeUtc(source, built.AddMinutes(-1));
        File.SetLastWriteTimeUtc(stamp, built);

        Assert.False(DotnetProjects.SeederStale(tooling.Root, Path.Combine(backend.Root, ".")));
        Assert.True(DotnetProjects.SeederStale(tooling.Root, tooling.Root));
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow);
        Assert.True(DotnetProjects.SeederStale(tooling.Root, backend.Root));
        Assert.Contains($"-p:EmsmartBackendRoot={backend.Root}", DotnetProjects.BuildCommand(project, false, false, backend.Root));
    }

    [Fact]
    public void UpAcceptsDetachedApiProfileWithoutFrontend()
    {
        var options = CliOptions.Parse(["up", "--only", "api", "--no-frontend", "--detach", "--json"]);
        Assert.True(options.Has("--detach"));
        Assert.True(options.Json);
        Assert.Equal(90, options.WaitTimeoutSeconds);
        Assert.Equal(15, CliOptions.Parse(["up", "--wait-timeout", "15"]).WaitTimeoutSeconds);
    }

    [Fact]
    public void SeedSchemaPassesEntityNameThrough()
    {
        var options = CliOptions.Parse(["seed-schema", "--entity", "ApprovalRuleCheck", "--json"]);
        Assert.Equal(["schema", "--entity", "ApprovalRuleCheck", "--json"], DotnetProjects.SeederArguments(options));
    }

    [Fact]
    public void DotnetChildDoesNotInheritSeederOrConnectionOverrides()
    {
        var start = new ProcessStartInfo("dotnet");
        start.Environment["EMSEEDER_CONNECTION"] = "override";
        start.Environment["ConnectionStrings__DefaultConnection"] = "override";
        start.Environment["E2_TEST_SENTINEL"] = "keep";
        DotnetProjects.ConfigureDotnet(start);
        Assert.False(start.Environment.ContainsKey("EMSEEDER_CONNECTION"));
        Assert.False(start.Environment.ContainsKey("ConnectionStrings__DefaultConnection"));
        Assert.Equal("keep", start.Environment["E2_TEST_SENTINEL"]);
    }

    [Fact]
    public void SeedPassesDryRunAndJsonWithNoDefaultModeOverride()
    {
        var options = CliOptions.Parse(["seed", "--db", "lab", "--spec", "{\"key\": \"space here\"}", "--json", "--dry-run"]);
        Assert.Equal(["run", "--spec", "{\"key\": \"space here\"}", "--dry-run", "--json"],
            DotnetProjects.SeederArguments(options));
    }

    [Fact]
    public void SeedPassesExplicitModeAndSeed()
    {
        var options = CliOptions.Parse(["seed", "--scenario", "basic", "--mode", "append", "--seed", "-7", "--yes"]);
        Assert.Equal(["run", "--scenario", "basic", "--mode", "append", "--seed", "-7", "--yes"],
            DotnetProjects.SeederArguments(options));
    }

    [Fact]
    public void SeedRequiresExactlyOneSource()
    {
        Assert.Throws<CliException>(() => DotnetProjects.SeederArguments(CliOptions.Parse(["seed"])));
        Assert.Throws<CliException>(() => DotnetProjects.SeederArguments(CliOptions.Parse(["seed", "--spec", "{}", "--scenario", "basic"])));
    }

    [Fact]
    public void SeedValidateKeepsCommonFlagsAndResolvesFileFromCaller()
    {
        var path = Path.Combine("fixtures", "file with spaces.json");
        var options = CliOptions.Parse(["seed-validate", "--db", "lab", "--", "--spec-file", path, "--json"]);
        Assert.Equal(["validate", "--spec-file", Path.GetFullPath(path), "--json"], DotnetProjects.SeederArguments(options));
        Assert.Equal("lab", options.ExplicitDb);
    }

    [Fact]
    public void SeedValidateAcceptsAScenarioName()
    {
        var options = CliOptions.Parse(["seed-validate", "--scenario", "dev-default"]);
        Assert.Equal(["validate", "--scenario", "dev-default"], DotnetProjects.SeederArguments(options));
    }

    [Fact]
    public void RecipeIsNoLongerASeedSource()
    {
        Assert.Throws<CliException>(() => CliOptions.Parse(["seed", "--recipe", "basic"]));
    }

    [Theory]
    [InlineData("seed-schema", "schema")]
    [InlineData("seed-list", "list")]
    public void SeederCatalogCommandsPassThroughJson(string command, string verb)
    {
        Assert.Equal([verb, "--json"], DotnetProjects.SeederArguments(CliOptions.Parse([command, "--json"])));
    }

    [Fact]
    public void ResolveBackendPrefersRunningStackOverConfiguredBackend()
    {
        using var root = new TemporaryDirectory();
        using var configured = new TemporaryDirectory();
        using var running = new TemporaryDirectory();
        configured.Write("src/WebApi/WebAPI.csproj", "<Project />");
        running.Write("src/WebApi/WebAPI.csproj", "<Project />");

        var resolved = Program.ResolveBackend(root.Root, explicitBackend: null, configuredBackend: configured.Root,
            currentDirectory: root.Root, runningBackend: running.Root);

        Assert.Equal(Path.GetFullPath(running.Root), resolved);
    }

    [Fact]
    public void SqlCommandExtractsTableNamesAndClosestMatches()
    {
        var tables = SqlCommand.ExtractTableNames(
            """SELECT p.id, a.name FROM public.provider p JOIN "provider_alias" a ON a.provider_id = p.id""");
        Assert.Equal(["provider", "provider_alias"], tables);

        var closest = SqlCommand.ClosestMatches("provider_aliass", ["encounter", "provider", "provider_alias", "payor"], 2);
        Assert.Equal("provider_alias", closest[0]);
    }
}
