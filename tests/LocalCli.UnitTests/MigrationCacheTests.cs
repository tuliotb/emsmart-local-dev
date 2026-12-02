using System.Runtime.InteropServices;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class MigrationCacheTests
{
    [Fact]
    public void HashMatchesTheLegacyAlgorithmAcrossSeparatorsAndInputOrder()
    {
        using var directory = new TemporaryDirectory();
        var first = directory.Write("a/1.cs", "alpha");
        var second = directory.Write("z/2.sql", "beta");
        var unix = MigrationCache.HashFiles([("a/1.cs", first), ("z/2.sql", second)]);
        var windows = MigrationCache.HashFiles([(@"z\2.sql", second), (@"a\1.cs", first)]);
        Assert.Equal("38253842807a", unix);
        Assert.Equal(unix, windows);
    }

    [Fact]
    public void MigrationHashesDependOnContentsAndNotOnCheckout()
    {
        using var first = new TemporaryDirectory();
        using var second = new TemporaryDirectory();
        foreach (var directory in new[] { first, second })
        {
            directory.Write(MigrationCache.E2Migrations + "/1_Init.cs", "e2");
            directory.Write(MigrationCache.BrMigrations + "/Sql/Up/1.sql", "SELECT 1;");
        }

        var expected = MigrationCache.Hashes(first.Root);
        Assert.Equal(expected, MigrationCache.Hashes(second.Root));
        Assert.All(expected.Values, hash => Assert.Equal(12, hash.Length));
        second.Write(MigrationCache.E2Migrations + "/1_Init.cs", "changed");

        var changed = MigrationCache.Hashes(second.Root);
        Assert.NotEqual(expected["e2"], changed["e2"]);
        Assert.Equal(expected["br"], changed["br"]);
    }

    [Fact]
    public void BillingHashIncludesCsAndSqlWhileE2HashIgnoresNonCs()
    {
        using var directory = new TemporaryDirectory();
        directory.Write(MigrationCache.E2Migrations + "/1_Init.cs", "e2");
        directory.Write(MigrationCache.BrMigrations + "/1_Init.cs", "br");
        directory.Write(MigrationCache.BrMigrations + "/Sql/Up/1.sql", "SELECT 1;");
        var before = MigrationCache.Hashes(directory.Root);
        directory.Write(MigrationCache.E2Migrations + "/notes.txt", "ignored");
        directory.Write(MigrationCache.BrMigrations + "/Sql/Up/1.sql", "SELECT 2;");

        var after = MigrationCache.Hashes(directory.Root);
        Assert.Equal(before["e2"], after["e2"]);
        Assert.NotEqual(before["br"], after["br"]);

        directory.Write(MigrationCache.BrMigrations + "/1_Init.cs", "changed");
        Assert.NotEqual(after["br"], MigrationCache.Hashes(directory.Root)["br"]);
    }

    [Theory]
    [InlineData(false, "emsmart_tpl_aaaaaaaaaaaa_bbbbbbbbbbbb")]
    [InlineData(true, "emsmart_tpl_aaaaaaaaaaaa_nobr")]
    public void TemplateNameIncludesOnlyRequestedMigrationSets(bool skipBr, string expected)
    {
        var hashes = new Dictionary<string, string> { ["e2"] = "aaaaaaaaaaaa", ["br"] = "bbbbbbbbbbbb" };
        Assert.Equal(expected, MigrationCache.TemplateName(hashes, skipBr));
    }

    [Theory]
    [InlineData("e2", true, "e2-bundle.exe")]
    [InlineData("br", true, "br-bundle.exe")]
    [InlineData("e2", false, "e2-bundle")]
    [InlineData("br", false, "br-bundle")]
    public void BundleFilenameMatchesOperatingSystem(string kind, bool windows, string expected)
    {
        Assert.Equal(expected, MigrationCache.BundleFilename(kind, windows));
    }

    [Fact]
    public void BillingBundleRequiresSqlAndNewBundlesMustMatchRuntime()
    {
        using var directory = new TemporaryDirectory();
        Assert.False(MigrationCache.BundleReady(directory.Root, "e2", windows: false));

        directory.Write("e2-bundle", "");
        directory.Write("br-bundle", "");
        Assert.True(MigrationCache.BundleReady(directory.Root, "e2", windows: false));
        Assert.False(MigrationCache.BundleReady(directory.Root, "br", windows: false));
        directory.Write("Migrations/Sql/setup.sql", "");
        Assert.True(MigrationCache.BundleReady(directory.Root, "br", windows: false));
        Assert.False(MigrationCache.BundleReady(directory.Root, "br", windows: true));
        directory.Write("runtime-identifier", "different-rid");
        Assert.False(MigrationCache.BundleReady(directory.Root, "br", windows: false));
        directory.Write("runtime-identifier", RuntimeInformation.RuntimeIdentifier);
        Assert.True(MigrationCache.BundleReady(directory.Root, "br", windows: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CacheEnvironmentOverrideWinsOnEitherPlatform(bool windows)
    {
        var custom = Path.GetFullPath("e2-custom-cache");
        Assert.Equal(custom, MigrationCache.SelectDirectory(custom, windows, "local-app-data", "home"));
    }

    [Fact]
    public void CacheDefaultsToLocalAppDataOnWindows()
    {
        Assert.Equal(Path.Combine("local-app-data", "emsmart-local", "migrations"),
            MigrationCache.SelectDirectory(null, true, "local-app-data", "home"));
    }

    [Fact]
    public void CacheDefaultsToDotCacheOnUnix()
    {
        Assert.Equal(Path.Combine("home", ".cache", "emsmart-local", "migrations"),
            MigrationCache.SelectDirectory("", false, "local-app-data", "home"));
    }
}
