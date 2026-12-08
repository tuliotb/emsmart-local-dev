using EMSmartApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.Model;

/// <summary>
/// Run-scoped state shared by the engine, baseline and spec runner: the DbContext,
/// a stable clock and random stream derived from the seed, and the rows the run touched.
/// </summary>
public sealed class SeedContext(ApplicationDbContext db, int seed = 12345, CancellationToken cancellationToken = default)
{
    private readonly Dictionary<Type, List<object>> _rows = new();
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _metrics = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EncountersRequested"] = 0, ["EncountersCreated"] = 0, ["EncountersReused"] = 0
    };

    public ApplicationDbContext Db { get; } = db;
    public int Seed { get; } = seed;
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public DateTime Now { get; } = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).AddMinutes(Math.Abs(seed % 1440));
    public Random Random { get; private set; } = new(seed);

    public T Register<T>(T row) where T : class
    {
        if (_seen.Add(row))
        {
            var type = row.GetType();
            if (!_rows.TryGetValue(type, out var rows))
            {
                _rows[type] = rows = [];
            }
            rows.Add(row);
        }
        return row;
    }

    public IReadOnlyList<object> GetCached(Type type) => _rows.TryGetValue(type, out var rows) ? rows : [];

    public IEnumerable<T> GetCreated<T>() where T : class => GetCached(typeof(T)).Cast<T>();

    public void RecordEncounter(bool created)
    {
        _metrics["EncountersRequested"]++;
        _metrics[created ? "EncountersCreated" : "EncountersReused"]++;
    }

    public Dictionary<string, int> Metrics => new(_metrics, StringComparer.OrdinalIgnoreCase);


    public Dictionary<string, int> CreatedCounts => _rows.ToDictionary(pair => pair.Key.Name, pair => pair.Value.Count);

    /// <summary>Readable natural keys of registered rows, such as Payor.InternalName=MEDICARE.</summary>
    public List<string> NaturalKeys()
    {
        string[] names = ["EncounterNumber", "InternalName", "ExternalName", "Name", "GeneralDescription", "DisplayName"];
        return _rows.SelectMany(pair => pair.Value.Select(row => names
                .Select(name => pair.Key.GetProperty(name))
                .Where(property => property?.PropertyType == typeof(string))
                .Select(property => (Name: property!.Name, Value: property.GetValue(row) as string))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value.Value)) is { Value: { } value } match
                    ? $"{pair.Key.Name}.{match.Name}={value}" : null))
            .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Forgets run state after a rollback so the context can be reused.</summary>
    public void Reset()
    {
        _rows.Clear();
        _seen.Clear();
        foreach (var name in _metrics.Keys.ToArray())
        {
            _metrics[name] = 0;
        }
        Random = new Random(Seed);
        Db.ChangeTracker.Clear();
    }

    internal DbContext DbContext => Db;
}
