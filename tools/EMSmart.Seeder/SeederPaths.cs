namespace EMSmart.Seeder;

internal static class SeederPaths
{
    internal static string? FindToolingRoot()
    {
        string? backendRoot = null;
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var root = directory.FullName;
                if (File.Exists(Path.Combine(root, "tools", "EMSmart.Seeder", "EMSmart.Seeder.csproj")))
                {
                    return root;
                }

                if (backendRoot is null && File.Exists(Path.Combine(root, "EMSmartApi.sln")))
                {
                    backendRoot = root;
                }
            }
        }

        return backendRoot;
    }
}
