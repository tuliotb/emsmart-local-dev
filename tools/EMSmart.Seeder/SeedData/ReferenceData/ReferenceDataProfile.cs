using EMSmart.Seeder;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

/// <summary>
/// Curated reference-data profile describing how much of each stage export table is safe/useful for local seeding.
/// </summary>
public sealed record ReferenceDataProfile
{
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string? Description { get; init; }
    public required string SourceDirectory { get; init; }
    public IReadOnlyList<string> ExcludeNamePatterns { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, ReferenceDataTableProfile> Tables { get; init; } =
        new Dictionary<string, ReferenceDataTableProfile>(StringComparer.OrdinalIgnoreCase);
}

public sealed record ReferenceDataTableProfile
{
    public bool IncludeAll { get; init; }
    public int? MaxRows { get; init; }
    public IReadOnlyList<int> SourceIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> PreferredNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> PreferredCodes { get; init; } = Array.Empty<string>();
    public bool ActiveOnly { get; init; }
    public bool ReferencedOnly { get; init; }
    public bool Skip { get; init; }
    public string? SkipReason { get; init; }
}

public static class ReferenceDataProfileLoader
{
    public const string DefaultProfileName = "local-default";
    public const string ReferenceDataProfileParameter = "referenceDataProfile";
    public const string UseReferenceDataParameter = "useReferenceData";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new ReferenceDataTablesConverter() }
    };

    public static bool TryGetRequestedProfile(IReadOnlyDictionary<string, object?> parameters, out string profileName)
    {
        profileName = string.Empty;

        if (parameters.TryGetValue(ReferenceDataProfileParameter, out var profileValue) && profileValue is not null)
        {
            var value = profileValue.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(value) || value.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            profileName = value.Equals("default", StringComparison.OrdinalIgnoreCase)
                ? DefaultProfileName
                : value;
            return true;
        }

        if (parameters.TryGetValue(UseReferenceDataParameter, out var boolValue) && boolValue is not null && IsTruthy(boolValue))
        {
            profileName = DefaultProfileName;
            return true;
        }

        return false;
    }

    public static ReferenceDataProfile Load(string profileNameOrPath = DefaultProfileName)
    {
        var path = ResolveProfilePath(profileNameOrPath)
            ?? throw new FileNotFoundException($"Reference data profile not found: {profileNameOrPath}", profileNameOrPath);

        var json = File.ReadAllText(path);
        var profile = JsonSerializer.Deserialize<ReferenceDataProfile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to parse reference data profile '{path}'.");

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new InvalidOperationException($"Reference data profile '{path}' is missing name.");
        }

        if (string.IsNullOrWhiteSpace(profile.SourceDirectory))
        {
            throw new InvalidOperationException($"Reference data profile '{path}' is missing sourceDirectory.");
        }

        return profile;
    }

    public static string ResolveSourceDirectory(ReferenceDataProfile profile)
    {
        if (Path.IsPathRooted(profile.SourceDirectory))
        {
            return profile.SourceDirectory;
        }

        var repoRoot = SeederPaths.FindToolingRoot();
        var candidates = new List<string>
        {
            Path.Combine(Directory.GetCurrentDirectory(), profile.SourceDirectory),
            Path.Combine(Directory.GetCurrentDirectory(), "reference-data", profile.SourceDirectory),
            Path.Combine(AppContext.BaseDirectory, "reference-data", profile.SourceDirectory)
        };

        if (repoRoot is not null)
        {
            candidates.Add(Path.Combine(repoRoot, "tools", "EMSmart.Seeder", "reference-data", profile.SourceDirectory));
        }

        return candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists)
            ?? throw new DirectoryNotFoundException($"Reference data source directory '{profile.SourceDirectory}' was not found.");
    }

    internal static string? ResolveProfilePath(string profileNameOrPath)
    {
        var candidates = new List<string>();
        var fileName = profileNameOrPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? profileNameOrPath
            : profileNameOrPath + ".json";

        if (Path.IsPathRooted(profileNameOrPath))
        {
            candidates.Add(profileNameOrPath);
        }
        else
        {
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), profileNameOrPath));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), fileName));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "tools", "EMSmart.Seeder", "reference-data", "profiles", fileName));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "reference-data", "profiles", fileName));

            var repoRoot = SeederPaths.FindToolingRoot();
            if (repoRoot is not null)
            {
                candidates.Add(Path.Combine(repoRoot, "tools", "EMSmart.Seeder", "reference-data", "profiles", fileName));
            }
        }

        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    private static bool IsTruthy(object value)
    {
        if (value is bool boolValue)
        {
            return boolValue;
        }

        var text = value.ToString();
        return bool.TryParse(text, out var parsed)
            ? parsed
            : text is not null && (text.Equals("1", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class ReferenceDataTablesConverter : JsonConverter<IReadOnlyDictionary<string, ReferenceDataTableProfile>>
    {
        public override IReadOnlyDictionary<string, ReferenceDataTableProfile> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var dictionary = JsonSerializer.Deserialize<Dictionary<string, ReferenceDataTableProfile>>(ref reader, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return dictionary is null
                ? new Dictionary<string, ReferenceDataTableProfile>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ReferenceDataTableProfile>(dictionary, StringComparer.OrdinalIgnoreCase);
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<string, ReferenceDataTableProfile> value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value, options);
        }
    }
}