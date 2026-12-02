namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

public sealed class ReferenceDataImportResult
{
    private readonly Dictionary<string, int> _imported = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _reused = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _skipped = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _warnings = new();

    public string ProfileName { get; init; } = ReferenceDataProfileLoader.DefaultProfileName;
    public string ProfileVersion { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, int> Imported => _imported;
    public IReadOnlyDictionary<string, int> Reused => _reused;
    public IReadOnlyDictionary<string, int> Skipped => _skipped;
    public IReadOnlyList<string> Warnings => _warnings;

    public void CountImported(string table) => Increment(_imported, table);
    public void CountReused(string table) => Increment(_reused, table);
    public void CountSkipped(string table, string reason) => Increment(_skipped, $"{table}:{reason}");
    public void AddWarning(string warning) => _warnings.Add(warning);

    public IEnumerable<string> ToRunWarnings()
    {
        var importedSummary = _imported.Count == 0
            ? "no new rows"
            : string.Join(", ", _imported.OrderBy(kvp => kvp.Key).Select(kvp => $"{kvp.Key}={kvp.Value}"));
        var reusedSummary = _reused.Count == 0
            ? "no reused rows"
            : string.Join(", ", _reused.OrderBy(kvp => kvp.Key).Select(kvp => $"{kvp.Key}={kvp.Value}"));
        var skippedSummary = _skipped.Count == 0
            ? "no skipped rows"
            : string.Join(", ", _skipped.OrderBy(kvp => kvp.Key).Select(kvp => $"{kvp.Key}={kvp.Value}"));

        yield return $"Reference data profile '{ProfileName}' ({ProfileVersion}) imported/upserted: {importedSummary}; reused: {reusedSummary}; skipped: {skippedSummary}.";

        foreach (var warning in _warnings)
        {
            yield return warning;
        }
    }

    private static void Increment(Dictionary<string, int> dictionary, string key)
    {
        dictionary.TryGetValue(key, out var current);
        dictionary[key] = current + 1;
    }
}

public sealed class ReferenceDataIdMap
{
    private readonly Dictionary<string, Dictionary<int, int>> _map = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string table, int sourceId, int localId)
    {
        if (!_map.TryGetValue(table, out var tableMap))
        {
            tableMap = new Dictionary<int, int>();
            _map[table] = tableMap;
        }

        tableMap[sourceId] = localId;
    }

    public bool TryGet(string table, int? sourceId, out int localId)
    {
        localId = default;
        return sourceId.HasValue
            && _map.TryGetValue(table, out var tableMap)
            && tableMap.TryGetValue(sourceId.Value, out localId);
    }

    public int? GetOptional(string table, int? sourceId)
    {
        return TryGet(table, sourceId, out var localId) ? localId : null;
    }

    public bool ContainsSource(string table, int? sourceId)
    {
        return TryGet(table, sourceId, out _);
    }
}