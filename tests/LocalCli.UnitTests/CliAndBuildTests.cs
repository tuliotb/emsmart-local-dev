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
    public void UpPassesAspireArgumentsAndUsesWithMigrationsForTheEnvironment(bool withMigrations, string skip)
    {
        string[] args = ["up", "--backend", "other backend", "--frontend", "other frontend", "--db", "lab", "--no-billing-rules"];
        var options = CliOptions.Parse(withMigrations ? [.. args, "--with-migrations"] : args);
        Assert.Equal(
            [$"--Emsmart:Backend={Path.GetFullPath("other backend")}", $"--Emsmart:Frontend={Path.GetFullPath("other frontend")}",
                "--Emsmart:Database=lab", "--Emsmart:IncludeBillingRules=false"],
            Program.UpArguments(options, options.Value("--backend")!));
        Assert.Equal(skip, Program.SkipMigrations(options));
    }

    [Fact]
    public void UpKeepsAppHostDefaultsForOmittedDatabaseAndFrontend()
    {
        var options = CliOptions.Parse(["up"]);
        Assert.Equal($"--Emsmart:Backend={Path.GetFullPath(".")}", Assert.Single(Program.UpArguments(options, ".")));
    }

    [Theory]
    [InlineData("lgtm")]
    [InlineData("aspire")]
    public void UpPassesExplicitOtlpTarget(string target)
    {
        var options = CliOptions.Parse(["up", "--only", "api", "--otel", target, "--detach"]);
        Assert.Contains($"--Emsmart:OtlpTarget={target}", Program.UpArguments(options, "."));
    }

    [Fact]
    public void UpRejectsAnUnknownOtlpTarget()
    {
        Assert.Throws<CliException>(() => CliOptions.Parse(["up", "--otel", "invalid"]));
    }

    [Fact]
    public void UpPassesWorkerQueueAndBuildsExpectedTargets()
    {
        var apiOnly = CliOptions.Parse(["up", "--only", "api", "--detach"]);
        Assert.Equal(["api"], DotnetProjects.UpBuildTargets(apiOnly));

        var apiWithWorker = CliOptions.Parse(["up", "--only", "api", "--worker-queue", "encounter-import-queue", "--detach"]);
        Assert.Contains("--Emsmart:WorkerQueueId=encounter-import-queue", Program.UpArguments(apiWithWorker, "."));
        Assert.Equal(["api", "worker"], DotnetProjects.UpBuildTargets(apiWithWorker));

        var full = CliOptions.Parse(["up", "--detach"]);
        Assert.Equal(["api", "br"], DotnetProjects.UpBuildTargets(full));

        var fullNoBr = CliOptions.Parse(["up", "--no-billing-rules", "--no-build", "--detach"]);
        Assert.Equal(["api"], DotnetProjects.UpBuildTargets(fullNoBr));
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
        Assert.Equal(Path.Combine(directory.Root, "configured backend"), Program.ResolveBackend(tooling, null, local.Backend));
        var explicitBackend = Path.Combine(directory.Root, "override");
        Assert.Equal(explicitBackend, Program.ResolveBackend(tooling, explicitBackend, local.Backend));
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
        Assert.Equal(Path.GetFullPath(Path.Combine(directory.Root, relativeBackend)), Program.ResolveBackend(tooling, null, null));
    }

    [Fact]
    public void MissingBackendExplainsBothWaysToSelectOne()
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<CliException>(() => Program.ResolveBackend(Path.Combine(directory.Root, "tooling"), null, null));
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
        Assert.Contains("--Emsmart:Profile=api", Program.UpArguments(options, "."));
        Assert.Contains("--Emsmart:IncludeFrontend=false", Program.UpArguments(options, "."));
        Assert.Equal(15, CliOptions.Parse(["up", "--wait-timeout", "15"]).WaitTimeoutSeconds);
    }

    [Fact]
    public void SeedSchemaPassesEntityNameThrough()
    {
        var options = CliOptions.Parse(["seed-schema", "--entity", "ApprovalRuleCheck", "--json"]);
        Assert.Equal(["schema", "--entity", "ApprovalRuleCheck", "--json"], DotnetProjects.SeederArguments(options, "."));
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
            DotnetProjects.SeederArguments(options, "."));
    }

    [Fact]
    public void SeedPassesExplicitModeAndSeed()
    {
        var options = CliOptions.Parse(["seed", "--scenario", "basic", "--mode", "append", "--seed", "-7", "--yes"]);
        Assert.Equal(["run", "--scenario", "basic", "--mode", "append", "--seed", "-7", "--yes"],
            DotnetProjects.SeederArguments(options, "."));
    }

    [Fact]
    public void SeedRequiresExactlyOneSource()
    {
        Assert.Throws<CliException>(() => DotnetProjects.SeederArguments(CliOptions.Parse(["seed"]), "."));
        Assert.Throws<CliException>(() => DotnetProjects.SeederArguments(CliOptions.Parse(["seed", "--spec", "{}", "--scenario", "basic"]), "."));
    }

    [Fact]
    public void SeedValidateKeepsCommonFlagsAndResolvesFileFromCaller()
    {
        var path = Path.Combine("fixtures", "file with spaces.json");
        var options = CliOptions.Parse(["seed-validate", "--db", "lab", "--", "--spec-file", path, "--json"]);
        Assert.Equal(["validate", "--spec-file", Path.GetFullPath(path), "--json"], DotnetProjects.SeederArguments(options, "."));
        Assert.Equal("lab", options.ExplicitDb);
    }

    [Fact]
    public void ResolvesRecipeNamesAndFilePaths()
    {
        using var directory = new TemporaryDirectory();
        var recipe = directory.Write("tools/EMSmart.Seeder/Recipes/group/test-recipe.json", "{}");
        Assert.Equal(recipe, DotnetProjects.ResolveRecipe(directory.Root, "test-recipe"));
        Assert.Equal(recipe, DotnetProjects.ResolveRecipe(directory.Root, recipe));
        Assert.Throws<CliException>(() => DotnetProjects.ResolveRecipe(directory.Root, "no-such-recipe"));
    }

    [Theory]
    [InlineData("seed-schema", "schema")]
    [InlineData("seed-list", "list")]
    public void SeederCatalogCommandsPassThroughJson(string command, string verb)
    {
        Assert.Equal([verb, "--json"], DotnetProjects.SeederArguments(CliOptions.Parse([command, "--json"]), "."));
    }
}
