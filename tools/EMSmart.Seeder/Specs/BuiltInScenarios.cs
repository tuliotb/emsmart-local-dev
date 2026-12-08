using System.Text.Json;
using EMSmart.Seeder.Model;

namespace EMSmart.Seeder.Specs;

/// <summary>
/// The checked-in specs under scenarios/*.json. A Seeder running from the tooling repository reads the source
/// folder, so a new or edited scenario is visible without a rebuild; elsewhere it reads the copy next to the build.
/// </summary>
public static class BuiltInScenarios
{
    public sealed record Entry(string Name, string Key, string? Description, string Path);

    private const string SourceFolder = "tools/EMSmart.Seeder";

    public static string Directory => FindDirectory(AppContext.BaseDirectory);

    /// <summary>The nearest ancestor's tools/EMSmart.Seeder/scenarios, else the scenarios folder in <paramref name="baseDirectory"/>.</summary>
    internal static string FindDirectory(string baseDirectory)
    {
        for (var directory = new DirectoryInfo(baseDirectory); directory is not null; directory = directory.Parent)
        {
            var project = System.IO.Path.Combine(directory.FullName, SourceFolder);
            var source = System.IO.Path.Combine(project, "scenarios");
            if (System.IO.Directory.Exists(source) && File.Exists(System.IO.Path.Combine(project, "EMSmart.Seeder.csproj")))
            {
                return source;
            }
        }
        return System.IO.Path.Combine(baseDirectory, "scenarios");
    }

    public static IReadOnlyList<Entry> List() => List(Directory);

    internal static IReadOnlyList<Entry> List(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }
        return System.IO.Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal).Select(path =>
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            return new Entry(System.IO.Path.GetFileNameWithoutExtension(path),
                root.TryGetProperty("key", out var key) ? key.GetString() ?? "" : "",
                root.TryGetProperty("description", out var description) ? description.GetString() : null, path);
        }).ToArray();
    }

    /// <summary>Finds a scenario by file name (dev-default) or spec key (dev).</summary>
    public static Entry Resolve(string name)
    {
        var entries = List();
        return entries.FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
            entries.FirstOrDefault(entry => entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
            throw new SeedValidationException("resolve_scenario", null, "scenario", $"Unknown scenario: '{name}'.",
                $"Available scenarios: {string.Join(", ", entries.Select(entry => entry.Name))}. Use 'list' for descriptions.",
                "unknown_scenario");
    }
}
