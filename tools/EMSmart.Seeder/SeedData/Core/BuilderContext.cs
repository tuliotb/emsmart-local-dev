using System.Linq.Expressions;
using Bogus;
using EMSmartApi.Application.Common.Interfaces;
using EMSmartApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Context for managing entity creation and caching during seed data generation.
/// Tracks created entities to avoid duplicates and provides lookup functionality.
/// </summary>
public class BuilderContext
{
    private readonly IApplicationDbContext _dbContext;
    private readonly Dictionary<Type, List<object>> _createdEntities;
    private readonly Dictionary<Type, HashSet<object>> _createdEntityReferences;
    private readonly Dictionary<string, int> _metrics;
    private Random _random;
    private Lazy<Faker> _faker;
    private readonly int? _seed;
    private readonly Dictionary<Type, int> _deferredSaveTypes = new();

    public BuilderContext(IApplicationDbContext dbContext, int? seed = null, CancellationToken cancellationToken = default)
    {
        _dbContext = dbContext;
        _createdEntities = new Dictionary<Type, List<object>>();
        _createdEntityReferences = new Dictionary<Type, HashSet<object>>();
        _metrics = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _seed = seed;
        Now = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).AddMinutes((seed ?? 0) % 1440);
        CancellationToken = cancellationToken;
        (_random, _faker) = CreateRandomSources();
    }

    public IApplicationDbContext DbContext => _dbContext;
    public Random Random => _random;
    public int? Seed => _seed;
    public DateTime Now { get; }
    /// <summary>The immutable cancellation token for this seed run.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>
    /// Gets a deterministic Faker instance seeded from this context's seed value.
    /// If no seed was provided, returns an unseeded Faker (non-deterministic).
    /// Use this instead of new Faker() for reproducible seed data.
    /// </summary>
    public Faker Faker => _faker.Value;

    /// <summary>Returns whether builders for this entity type are in an explicit save-deferral scope.</summary>
    public bool AreSavesDeferredFor<TEntity>() where TEntity : class =>
        _deferredSaveTypes.ContainsKey(typeof(TEntity));

    /// <summary>
    /// Defers saves for one entity type until <see cref="FlushAsync"/> is called. Related
    /// entities continue to save immediately so generated IDs remain safe for legacy ID-only relationships.
    /// </summary>
    public IDisposable DeferSaveChangesFor<TEntity>() where TEntity : class
    {
        var type = typeof(TEntity);
        _deferredSaveTypes[type] = _deferredSaveTypes.GetValueOrDefault(type) + 1;
        return new SaveDeferralScope(this, type);
    }

    /// <summary>Persists all changes accumulated by an explicit save-deferral scope.</summary>
    public async Task FlushAsync()
    {
        CancellationToken.ThrowIfCancellationRequested();
        await _dbContext.SaveChangesAsync(CancellationToken);
        CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Returns counts of entities created and registered during the current seed run.
    /// </summary>
    public Dictionary<string, int> GetCreatedCounts()
    {
        return _createdEntities.ToDictionary(kvp => kvp.Key.Name, kvp => kvp.Value.Count);
    }

    /// <summary>
    /// Returns important generated natural keys from entities created during the current seed run.
    /// </summary>
    public List<string> GetCreatedNaturalKeys()
    {
        var keyPropertyNames = new[] { "EncounterNumber", "InternalName", "ExternalName", "Name", "GeneralDescription", "DisplayName" };
        var keys = new List<string>();

        foreach (var (type, entities) in _createdEntities)
        {
            foreach (var entity in entities)
            {
                foreach (var propertyName in keyPropertyNames)
                {
                    var property = type.GetProperty(propertyName);
                    if (property?.PropertyType != typeof(string))
                    {
                        continue;
                    }

                    var value = property.GetValue(entity) as string;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        keys.Add($"{type.Name}.{propertyName}={value}");
                        break;
                    }
                }
            }
        }

        return keys.Distinct().OrderBy(k => k).ToList();
    }

    /// <summary>Records a cumulative, structured metric for the current run.</summary>
    public void AddMetric(string name, int value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Metric name is required.", nameof(name));
        }

        _metrics[name] = _metrics.GetValueOrDefault(name) + value;
    }

    /// <summary>Returns a snapshot of structured metrics recorded during the current run.</summary>
    public Dictionary<string, int> GetMetrics() => new(_metrics, StringComparer.OrdinalIgnoreCase);

    /// <summary>Records a deterministic encounter request as created or reused.</summary>
    public void RecordEncounterProcessed(bool created)
    {
        _metrics.TryAdd("EncountersRequested", 0);
        _metrics.TryAdd("EncountersCreated", 0);
        _metrics.TryAdd("EncountersReused", 0);
        AddMetric("EncountersRequested", 1);
        AddMetric(created ? "EncountersCreated" : "EncountersReused", 1);
    }

    /// <summary>
    /// Register an entity as created (for cache lookups)
    /// </summary>
    public void Register<TEntity>(TEntity entity) where TEntity : class
    {
        var type = entity.GetType();
        if (!_createdEntities.TryGetValue(type, out var entities))
        {
            entities = new List<object>();
            _createdEntities[type] = entities;
            _createdEntityReferences[type] = new HashSet<object>(ReferenceEqualityComparer.Instance);
        }

        if (_createdEntityReferences[type].Add(entity))
        {
            entities.Add(entity);
        }
    }

    /// <summary>
    /// Get all created entities of a specific type
    /// </summary>
    public List<TEntity> GetCreated<TEntity>() where TEntity : class
    {
        var entities = GetCreatedView<TEntity>();
        if (entities != null)
        {
            return entities.Cast<TEntity>().ToList();
        }
        return new List<TEntity>();
    }

    /// <summary>
    /// Get a random created entity of a specific type, or null if none exist
    /// </summary>
    public TEntity? GetRandom<TEntity>() where TEntity : class
    {
        var created = GetCreatedView<TEntity>();
        if (created == null || created.Count == 0)
        {
            return null;
        }

        return (TEntity)created[_random.Next(created.Count)];
    }

    /// <summary>
    /// Get a random created entity, or create a new one if none exist
    /// </summary>
    public async Task<TEntity> GetRandomOrCreate<TEntity>() where TEntity : class
    {
        CancellationToken.ThrowIfCancellationRequested();
        var existing = GetRandom<TEntity>();
        if (existing != null)
        {
            return existing;
        }

        // Create new entity using builder
        var builder = BuilderRegistry.CreateBuilder<TEntity>(this);
        return await builder.Build();
    }

    /// <summary>
    /// Gets an entity from cache, database, or creates it using a factory.
    /// Checks in order: 1) Context cache, 2) Database, 3) Factory creation.
    /// This enables scenarios to work standalone OR with BasicDataScenario.
    /// </summary>
    /// <param name="memoryPredicate">Predicate to check context cache</param>
    /// <param name="dbPredicate">Expression to query database</param>
    /// <param name="factory">Factory function to create entity if not found</param>
    public async Task<TEntity> GetOrCreateSingle<TEntity>(
        Func<TEntity, bool> memoryPredicate,
        Expression<Func<TEntity, bool>> dbPredicate,
        Func<Task<TEntity>> factory)
        where TEntity : class
    {
        // 1. Check context cache first (fastest)
        var existing = GetCreatedView<TEntity>()?.Cast<TEntity>().FirstOrDefault(memoryPredicate);
        if (existing != null)
        {
            RecordDeterministicLookup<TEntity>(created: false);
            return existing;
        }

        // 2. Check database (for idempotency across runs)
        var dbSet = _dbContext.GetDbSet<TEntity>();
        CancellationToken.ThrowIfCancellationRequested();
        var fromDb = await dbSet.FirstOrDefaultAsync(dbPredicate, CancellationToken);
        if (fromDb != null)
        {
            Register(fromDb);  // Cache for future calls
            RecordDeterministicLookup<TEntity>(created: false);
            return fromDb;
        }

        // 3. Create new using builder factory
        var created = await factory();
        RecordDeterministicLookup<TEntity>(created: true);
        // Factory should call Build() which registers automatically
        return created;
    }

    /// <summary>
    /// Specialized version of GetOrCreateSingle for name-based lookups (common case).
    /// Checks InternalName, ExternalName, or Name properties automatically.
    /// </summary>
    public async Task<TEntity> GetOrCreateSingleByName<TEntity>(
        string name,
        Func<Task<TEntity>> factory)
        where TEntity : class
    {
        var entityType = typeof(TEntity);
        var nameProperties = new[] { "InternalName", "ExternalName", "Name" }
            .Select(propName => entityType.GetProperty(propName))
            .Where(propInfo => propInfo != null && propInfo.PropertyType == typeof(string))
            .ToList();

        if (nameProperties.Count == 0)
        {
            throw new InvalidOperationException(
                $"{entityType.Name} does not expose InternalName, ExternalName, or Name. " +
                "Use GetOrCreateSingle with a custom predicate instead.");
        }

        // Memory predicate - try common name properties
        Func<TEntity, bool> memoryPredicate = entity =>
            nameProperties.Any(propInfo => (string?)propInfo!.GetValue(entity) == name);

        // DB predicate - build expression for matching name properties
        var parameter = Expression.Parameter(entityType, "entity");
        Expression? body = null;
        foreach (var propInfo in nameProperties)
        {
            var property = Expression.Property(parameter, propInfo!);
            var equals = Expression.Equal(property, Expression.Constant(name, typeof(string)));
            body = body == null ? equals : Expression.OrElse(body, equals);
        }

        var dbPredicate = Expression.Lambda<Func<TEntity, bool>>(body!, parameter);

        return await GetOrCreateSingle(memoryPredicate, dbPredicate, factory);
    }

    /// <summary>
    /// Gets multiple entities by key (from cache/DB) or creates them with a factory.
    /// </summary>
    public async Task<List<TEntity>> GetOrCreateMultiple<TEntity, TKey>(
        IEnumerable<TKey> keys,
        Expression<Func<TEntity, TKey>> keySelector,
        Func<TKey, Task<TEntity>> factory)
        where TEntity : class
    {
        var keyList = keys.ToList();
        var results = new List<TEntity>(keyList.Count);
        var keyFunc = keySelector.Compile();
        var parameter = keySelector.Parameters[0];

        foreach (var key in keyList)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var localKey = key;
            var body = Expression.Equal(
                keySelector.Body,
                Expression.Constant(localKey, typeof(TKey)));
            var dbPredicate = Expression.Lambda<Func<TEntity, bool>>(body, parameter);

            var entity = await GetOrCreateSingle(
                e => EqualityComparer<TKey>.Default.Equals(keyFunc(e), localKey),
                dbPredicate,
                () => factory(localKey));

            results.Add(entity);
        }

        return results;
    }

    /// <summary>
    /// Gets multiple entities by name (InternalName/ExternalName/Name) or creates them.
    /// </summary>
    public async Task<List<TEntity>> GetOrCreateMultipleByName<TEntity>(
        IEnumerable<string> names,
        Func<string, Task<TEntity>> factory)
        where TEntity : class
    {
        var nameList = names.ToList();
        var results = new List<TEntity>(nameList.Count);

        foreach (var name in nameList)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var entity = await GetOrCreateSingleByName<TEntity>(name, () => factory(name));
            results.Add(entity);
        }

        return results;
    }

    /// <summary>
    /// Gets all cached entities that match the predicate.
    /// </summary>
    public List<TEntity> GetFiltered<TEntity>(Func<TEntity, bool> predicate) where TEntity : class
    {
        var created = GetCreatedView<TEntity>();
        return created == null
            ? new List<TEntity>()
            : created.Cast<TEntity>().Where(predicate).ToList();
    }

    /// <summary>
    /// Gets a random entity from cached entities that match the predicate.
    /// Returns null if no matching entities found.
    /// </summary>
    public TEntity? GetRandomFiltered<TEntity>(Func<TEntity, bool> predicate) where TEntity : class
    {
        var filtered = GetFiltered(predicate);
        return filtered.Count > 0 ? filtered[Random.Next(filtered.Count)] : null;
    }

    /// <summary>
    /// Check if any entities of this type have been created
    /// </summary>
    public bool HasCreated<TEntity>() where TEntity : class
    {
        return GetCreatedView<TEntity>()?.Count > 0;
    }

    /// <summary>
    /// Resets all run-scoped state, including deterministic random streams.
    /// </summary>
    public void ClearCache()
    {
        _createdEntities.Clear();
        _createdEntityReferences.Clear();
        _metrics.Clear();
        (_random, _faker) = CreateRandomSources();
    }

    private (Random Random, Lazy<Faker> Faker) CreateRandomSources()
    {
        var random = _seed.HasValue ? new Random(_seed.Value) : new Random();
        var referenceDate = Now.Date;
        var faker = new Lazy<Faker>(() =>
        {
            var value = new Faker("en");
            if (_seed.HasValue)
            {
                value.Random = new Randomizer(_seed.Value);
                value.Date.LocalSystemClock = () => referenceDate;
            }

            return value;
        });

        return (random, faker);
    }

    /// <summary>
    /// Returns the backing cache list for internal lookup paths without cloning it.
    /// The list must not be returned to callers because it is mutable.
    /// </summary>
    internal IReadOnlyList<object> GetCached(Type type) =>
        _createdEntities.TryGetValue(type, out var entities) ? entities : Array.Empty<object>();

    private List<object>? GetCreatedView<TEntity>() where TEntity : class
    {
        return _createdEntities.GetValueOrDefault(typeof(TEntity));
    }

    private void RecordDeterministicLookup<TEntity>(bool created) where TEntity : class
    {
        if (typeof(TEntity) != typeof(Encounter))
        {
            return;
        }

        RecordEncounterProcessed(created);
    }

    private sealed class SaveDeferralScope : IDisposable
    {
        private BuilderContext? _context;
        private readonly Type _entityType;

        public SaveDeferralScope(BuilderContext context, Type entityType)
        {
            _context = context;
            _entityType = entityType;
        }

        public void Dispose()
        {
            var context = Interlocked.Exchange(ref _context, null);
            if (context is null)
            {
                return;
            }

            var remaining = context._deferredSaveTypes.GetValueOrDefault(_entityType) - 1;
            if (remaining < 0)
            {
                throw new InvalidOperationException("Save deferral scopes were disposed out of balance.");
            }

            if (remaining == 0)
            {
                context._deferredSaveTypes.Remove(_entityType);
            }
            else
            {
                context._deferredSaveTypes[_entityType] = remaining;
            }
        }
    }

    /// <summary>
    /// Create multiple entities of the same type with default settings
    /// </summary>
    /// <param name="count">Number of entities to create</param>
    /// <returns>List of created entities</returns>
    public async Task<List<TEntity>> CreateMany<TEntity>(int count) where TEntity : class
    {
        var entities = new List<TEntity>();
        var entityName = typeof(TEntity).Name;
        var pluralName = GetPluralName(entityName);

        for (int i = 0; i < count; i++)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var builder = BuilderRegistry.CreateBuilder<TEntity>(this);
            var entity = await builder.Build();
            entities.Add(entity);
        }

        Console.WriteLine($"  ✓ Created {count} {pluralName}");
        return entities;
    }

    /// <summary>
    /// Create multiple entities with customization callback
    /// </summary>
    /// <param name="count">Number of entities to create</param>
    /// <param name="customization">Callback to customize each builder (receives builder and index)</param>
    /// <returns>List of created entities</returns>
    public async Task<List<TEntity>> CreateMany<TEntity>(
        int count,
        Func<EntityBuilderBase<TEntity>, int, EntityBuilderBase<TEntity>> customization) where TEntity : class
    {
        var entities = new List<TEntity>();
        var entityName = typeof(TEntity).Name;
        var pluralName = GetPluralName(entityName);

        for (int i = 0; i < count; i++)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var builder = BuilderRegistry.CreateBuilder<TEntity>(this);
            builder = customization(builder, i);
            var entity = await builder.Build();
            entities.Add(entity);
        }

        Console.WriteLine($"  ✓ Created {count} {pluralName}");
        return entities;
    }

    /// <summary>
    /// Simple pluralization for console output
    /// </summary>
    private string GetPluralName(string entityName)
    {
        // Handle common irregular plurals
        if (entityName.EndsWith("y") && !entityName.EndsWith("ay") && !entityName.EndsWith("ey") && !entityName.EndsWith("oy") && !entityName.EndsWith("uy"))
        {
            return entityName.Substring(0, entityName.Length - 1) + "ies";
        }
        if (entityName.EndsWith("s") || entityName.EndsWith("x") || entityName.EndsWith("ch") || entityName.EndsWith("sh"))
        {
            return entityName + "es";
        }
        if (entityName.EndsWith("is"))
        {
            return entityName.Substring(0, entityName.Length - 2) + "es";
        }
        return entityName + "s";
    }
}