using System.Reflection;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Factory for creating entity builders using reflection
/// </summary>
public static class BuilderRegistry
{
    private static readonly Dictionary<Type, Type> _builderTypes = new();

    static BuilderRegistry()
    {
        // Auto-discover all builder types
        RegisterBuildersFromAssembly(Assembly.GetExecutingAssembly());
    }

    /// <summary>
    /// Register all builders from an assembly
    /// </summary>
    private static void RegisterBuildersFromAssembly(Assembly assembly)
    {
        var builderTypes = assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsClass)
            .Where(t => t.BaseType != null && t.BaseType.IsGenericType)
            .Where(t => t.BaseType!.GetGenericTypeDefinition() == typeof(EntityBuilderBase<>));

        foreach (var builderType in builderTypes)
        {
            var entityType = builderType.BaseType!.GetGenericArguments()[0];
            _builderTypes[entityType] = builderType;
        }
    }

    /// <summary>
    /// Create a builder for the specified entity type
    /// </summary>
    public static EntityBuilderBase<TEntity> CreateBuilder<TEntity>(BuilderContext context) where TEntity : class
    {
        var entityType = typeof(TEntity);

        if (!_builderTypes.ContainsKey(entityType))
        {
            throw new InvalidOperationException($"No builder registered for entity type: {entityType.Name}");
        }

        var builderType = _builderTypes[entityType];
        var builder = Activator.CreateInstance(builderType, context);

        if (builder == null)
        {
            throw new InvalidOperationException($"Failed to create builder for: {entityType.Name}");
        }

        return (EntityBuilderBase<TEntity>)builder;
    }

    /// <summary>
    /// Check if a builder exists for the specified entity type
    /// </summary>
    public static bool HasBuilder<TEntity>() where TEntity : class
    {
        return _builderTypes.ContainsKey(typeof(TEntity));
    }
}