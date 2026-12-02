using Bogus;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Base class for all entity builders. Provides Bogus integration and common functionality.
/// </summary>
public abstract class EntityBuilderBase<TEntity> where TEntity : class
{
    protected readonly BuilderContext _context;
    protected TEntity? _entity;

    protected EntityBuilderBase(BuilderContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Gets the context-scoped Faker instance. When BuilderContext has a seed, this is deterministic.
    /// </summary>
    protected Faker _faker => _context.Faker;

    /// <summary>
    /// Gets the builder context for use in extension methods and presets.
    /// </summary>
    public BuilderContext Context => _context;

    /// <summary>
    /// Gets the Faker instance for use in extension methods and presets.
    /// </summary>
    public Faker Faker => _faker;

    /// <summary>
    /// Override this to provide default entity creation logic
    /// </summary>
    public abstract TEntity BuildDefault();

    /// <summary>
    /// Build the entity, save to database, and register in context
    /// </summary>
    public virtual async Task<TEntity> Build()
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        _entity ??= BuildDefault();

        // Validate required fields (basic check)
        if (_entity == null)
        {
            throw new InvalidOperationException($"BuildDefault() returned null for {typeof(TEntity).Name}");
        }

        // Save to database
        var dbSet = _context.DbContext.GetDbSet<TEntity>();
        dbSet.Add(_entity);

        if (_context.DbContext is DbContext dbContext)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            // Validation only reads Added entries, whose state is explicit from Add();
            // suppress the full DetectChanges sweep Entries() would otherwise run on
            // every build, which turns quadratic as the tracker grows. SaveChangesAsync
            // below still performs its own DetectChanges.
            var autoDetectChanges = dbContext.ChangeTracker.AutoDetectChangesEnabled;
            dbContext.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                ValidateTrackedEntities(dbContext);
            }
            finally
            {
                dbContext.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
            }
        }

        // Register immediately so later builders in the same explicit batch can resolve
        // the entity without querying for data that has not been flushed yet.
        _context.Register(_entity);

        if (!_context.AreSavesDeferredFor<TEntity>())
        {
            await _context.DbContext.SaveChangesAsync(_context.CancellationToken);
            _context.CancellationToken.ThrowIfCancellationRequested();
        }

        return _entity;
    }

    /// <summary>
    /// Build without saving to database (useful for setting up relationships)
    /// </summary>
    public virtual TEntity BuildWithoutSave()
    {
        _entity ??= BuildDefault();
        return _entity!;
    }

    /// <summary>
    /// Use an existing entity instead of creating a new one
    /// </summary>
    public EntityBuilderBase<TEntity> UseExisting(TEntity entity)
    {
        _entity = entity;
        return this;
    }

    /// <summary>
    /// Lazy initialization helper for fluent methods.
    /// Call this at the start of each With* method to ensure entity is initialized.
    /// </summary>
    protected void LazyInit()
    {
        _entity ??= BuildDefault();
    }

    /// <summary>
    /// Sets a property value and returns the builder for method chaining.
    /// </summary>
    protected TBuilder WithProperty<TBuilder, TValue>(Action<TEntity> setProperty)
        where TBuilder : EntityBuilderBase<TEntity>
    {
        LazyInit();
        setProperty(_entity!);
        return (TBuilder)(object)this;
    }

    /// <summary>
    /// Sets a navigation property. EF Core will automatically set the foreign key ID.
    /// This eliminates the need to manually set both the FK and navigation property.
    /// </summary>
    protected TBuilder SetNavigation<TBuilder, TRelated>(Action<TEntity> setNavigation)
        where TBuilder : EntityBuilderBase<TEntity>
        where TRelated : class
    {
        LazyInit();
        setNavigation(_entity!);
        return (TBuilder)(object)this;
    }

    /// <summary>
    /// Initializes a collection property if it's null and returns the collection.
    /// </summary>
    protected List<TItem> InitializeCollection<TItem>(Func<TEntity, List<TItem>?> getCollection, Action<TEntity, List<TItem>> setCollection)
    {
        LazyInit();
        var collection = getCollection(_entity!);
        if (collection == null)
        {
            collection = new List<TItem>();
            setCollection(_entity!, collection);
        }
        return collection;
    }

    /// <summary>
    /// Sets a boolean flag property and returns the builder.
    /// Use this for Enable/Disable method pairs.
    /// </summary>
    protected TBuilder SetFlag<TBuilder>(Action<TEntity> setFlag)
        where TBuilder : EntityBuilderBase<TEntity>
    {
        LazyInit();
        setFlag(_entity!);
        return (TBuilder)(object)this;
    }

    /// <summary>
    /// Conditionally applies a configuration if the condition is true.
    /// </summary>
    /// <example>
    /// builder.WithIf(age > 65, b => b.WithMedicareCoverage())
    /// </example>
    protected TBuilder WithIf<TBuilder>(bool condition, Action<TBuilder> configure)
        where TBuilder : EntityBuilderBase<TEntity>
    {
        if (condition)
        {
            configure((TBuilder)(object)this);
        }
        return (TBuilder)(object)this;
    }

    /// <summary>
    /// Generates a standardized error message for when no entities of a type are found.
    /// </summary>
    protected string NoEntitiesFoundMessage<T>() where T : class
    {
        return $"No {typeof(T).Name} entities found in context. Ensure BasicDataScenario runs first.";
    }

    private static void ValidateTrackedEntities(DbContext dbContext)
    {
        var errors = new List<string>();

        foreach (var entry in dbContext.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added))
        {
            var entityType = dbContext.Model.FindEntityType(entry.Entity.GetType());
            if (entityType == null)
            {
                continue;
            }

            TrimStringProperties(entry, entityType);
            ValidateRequiredStrings(entry, entityType, errors);
            ValidateRequiredDateTimes(entry, entityType, errors);
            ValidateRequiredForeignKeys(entry, entityType, errors);
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "SeedDataV2 validation failed:\n" + string.Join("\n", errors));
        }
    }

    private static void TrimStringProperties(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType)
    {
        foreach (var property in entityType.GetProperties())
        {
            if (property.ClrType != typeof(string))
            {
                continue;
            }

            var maxLength = property.GetMaxLength();
            if (!maxLength.HasValue)
            {
                continue;
            }

            var value = entry.Property(property.Name).CurrentValue as string;
            if (value == null || value.Length <= maxLength.Value)
            {
                continue;
            }

            entry.Property(property.Name).CurrentValue = value.Substring(0, maxLength.Value);
        }
    }

    private static void ValidateRequiredStrings(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType,
        List<string> errors)
    {
        foreach (var property in entityType.GetProperties())
        {
            if (property.ClrType != typeof(string) || property.IsNullable)
            {
                continue;
            }

            if (HasStoreDefaultValue(property))
            {
                continue;
            }

            var value = entry.Property(property.Name).CurrentValue as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"{entityType.ClrType.Name}.{property.Name} is required but missing.");
            }
        }
    }

    private static void ValidateRequiredDateTimes(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType,
        List<string> errors)
    {
        foreach (var property in entityType.GetProperties())
        {
            if (property.ClrType != typeof(DateTime) || property.IsNullable)
            {
                continue;
            }

            if (HasStoreDefaultValue(property))
            {
                continue;
            }

            var value = entry.Property(property.Name).CurrentValue;
            if (value is DateTime dateTime && dateTime == default)
            {
                errors.Add($"{entityType.ClrType.Name}.{property.Name} is required but missing.");
            }
        }
    }

    private static void ValidateRequiredForeignKeys(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType,
        List<string> errors)
    {
        foreach (var foreignKey in entityType.GetForeignKeys().Where(fk => fk.IsRequired))
        {
            var isMissing = foreignKey.Properties.Any(property =>
                IsDefaultValue(entry.Property(property.Name).CurrentValue, property.ClrType));

            if (!isMissing)
            {
                continue;
            }

            var navigation = foreignKey.DependentToPrincipal;
            if (navigation?.PropertyInfo != null)
            {
                var navigationValue = navigation.PropertyInfo.GetValue(entry.Entity);
                if (navigationValue != null)
                {
                    continue;
                }
            }

            var propertyNames = string.Join(", ", foreignKey.Properties.Select(p => p.Name));
            errors.Add($"{entityType.ClrType.Name} missing required FK(s): {propertyNames}.");
        }
    }

    private static bool IsDefaultValue(object? value, Type type)
    {
        if (value == null)
        {
            return true;
        }

        if (!type.IsValueType)
        {
            return false;
        }

        var defaultValue = Activator.CreateInstance(type);
        return value.Equals(defaultValue);
    }

    private static bool HasStoreDefaultValue(Microsoft.EntityFrameworkCore.Metadata.IProperty property)
    {
        return property.GetDefaultValue() != null || property.GetDefaultValueSql() != null;
    }
}