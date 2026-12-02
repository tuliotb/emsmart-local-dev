using System.Text.Json;

namespace EMSmart.Seeder.Recipes;

/// <summary>
/// JSON recipe structure for seed scenarios.
/// Recipes declare scenario, mode, seed, tenant, and optional parameter overrides.
/// They do NOT contain secrets or connection strings.
/// </summary>
public sealed class SeedRecipe
{
    /// <summary>Human-readable name for this recipe.</summary>
    public required string Name { get; init; }

    /// <summary>Description of what this recipe creates and when to use it.</summary>
    public required string Description { get; init; }

    /// <summary>Scenario name to run.</summary>
    public required string Scenario { get; init; }

    /// <summary>Run mode: Upsert, Append, or ResetScenario.</summary>
    public string Mode { get; init; } = "Upsert";

    /// <summary>Faker seed for deterministic data generation.</summary>
    public int FakerSeed { get; init; } = 12345;

    /// <summary>Tenant identifier.</summary>
    public string Tenant { get; init; } = "EMS|MC";

    /// <summary>Scenario parameters to override.</summary>
    public Dictionary<string, object?> Parameters { get; init; } = new();
}

/// <summary>
/// Loads and validates JSON recipe files.
/// </summary>
public static class RecipeLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// Loads a recipe from a JSON file path.
    /// </summary>
    public static SeedRecipe Load(string recipePath)
    {
        if (string.IsNullOrWhiteSpace(recipePath))
        {
            throw new ArgumentException("Recipe path cannot be empty.", nameof(recipePath));
        }

        var resolvedPath = ResolveRecipePath(recipePath);
        if (resolvedPath == null)
        {
            throw new FileNotFoundException($"Recipe file not found: {recipePath}", recipePath);
        }

        var json = File.ReadAllText(resolvedPath);
        if (!JsonParameterDuplicateScanner.TryValidate(json, out var validationError))
        {
            throw new InvalidOperationException($"Failed to parse recipe from '{resolvedPath}': {validationError}");
        }

        var recipe = JsonSerializer.Deserialize<SeedRecipe>(json, JsonOptions);

        if (recipe == null)
        {
            throw new InvalidOperationException($"Failed to parse recipe from '{resolvedPath}'. The file may be empty or malformed.");
        }

        return recipe;
    }

    /// <summary>
    /// Lists all JSON recipe files in the recipes directory.
    /// </summary>
    public static List<string> ListRecipes()
    {
        var recipesDir = ResolveRecipesDirectory();
        if (recipesDir == null)
        {
            return new List<string>();
        }

        return Directory.GetFiles(recipesDir, "*.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(recipesDir, f))
            .OrderBy(f => f)
            .ToList();
    }

    private static string? ResolveRecipePath(string recipePath)
    {
        var candidates = new List<string>();

        if (Path.IsPathRooted(recipePath))
        {
            candidates.Add(recipePath);
        }
        else
        {
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), recipePath));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, recipePath));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Recipes", recipePath));

            var repoRoot = SeederPaths.FindToolingRoot();
            if (repoRoot != null)
            {
                candidates.Add(Path.Combine(repoRoot, recipePath));
                candidates.Add(Path.Combine(repoRoot, "tools", "EMSmart.Seeder", "Recipes", recipePath));
            }
        }

        foreach (var candidate in candidates)
        {
            var fullPath = Path.GetFullPath(candidate);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }

            if (!fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath + ".json"))
            {
                return fullPath + ".json";
            }
        }

        return null;
    }

    private static string? ResolveRecipesDirectory()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Recipes"),
            Path.Combine(Directory.GetCurrentDirectory(), "Recipes")
        };

        var repoRoot = SeederPaths.FindToolingRoot();
        if (repoRoot != null)
        {
            candidates.Add(Path.Combine(repoRoot, "tools", "EMSmart.Seeder", "Recipes"));
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }
}
