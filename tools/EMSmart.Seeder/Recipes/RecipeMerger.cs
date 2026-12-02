using EMSmart.Seeder.Models;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmart.Seeder.Recipes;

/// <summary>
/// Merges recipe values with CLI overrides.
/// CLI overrides take precedence over recipe values.
/// </summary>
internal static class RecipeMerger
{
    /// <summary>
    /// Merges a recipe with a CLI parsed run request to produce the effective run request.
    /// CLI values override recipe values.
    /// </summary>
    public static SeedRunRequest Merge(SeedRecipe recipe, SeedRunRequest cliRequest)
    {
        var effectiveScenario = !string.IsNullOrWhiteSpace(cliRequest.Scenario)
            ? cliRequest.Scenario
            : recipe.Scenario;

        var mergedParameters = new Dictionary<string, object?>(recipe.Parameters);

        // CLI overrides override recipe defaults
        foreach (var kvp in cliRequest.Parameters)
        {
            mergedParameters[kvp.Key] = kvp.Value;
        }

        var effectiveTenant = cliRequest.TenantProvided ? cliRequest.Tenant : recipe.Tenant;
        var effectiveSeed = cliRequest.FakerSeedProvided ? cliRequest.FakerSeed : recipe.FakerSeed;
        var normalizedRecipeMode = recipe.Mode.Equals("reset-scenario", StringComparison.OrdinalIgnoreCase)
            ? nameof(SeedRunMode.ResetScenario)
            : recipe.Mode;
        if (!Enum.TryParse<SeedRunMode>(normalizedRecipeMode, ignoreCase: true, out var recipeMode))
        {
            throw new InvalidOperationException($"Recipe '{recipe.Name}' has invalid mode '{recipe.Mode}'. Valid values: upsert, append, reset-scenario.");
        }

        var effectiveMode = cliRequest.ModeProvided ? cliRequest.Mode : recipeMode;

        return new SeedRunRequest(
            effectiveScenario,
            RecipePath: null, // Already resolved
            effectiveTenant,
            effectiveSeed,
            effectiveMode,
            mergedParameters,
            cliRequest.ConnectionString,
            TenantProvided: cliRequest.TenantProvided,
            FakerSeedProvided: cliRequest.FakerSeedProvided,
            ModeProvided: cliRequest.ModeProvided
        );
    }
}