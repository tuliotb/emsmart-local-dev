namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Common extension methods for all entity builders
/// </summary>
public static class BuilderExtensions
{
    /// <summary>
    /// Apply an optional customization action to a builder.
    /// Useful for scenarios that accept optional builder customization callbacks.
    /// </summary>
    public static TBuilder WithCustomization<TBuilder, TEntity>(
        this TBuilder builder,
        Action<TBuilder>? customization)
        where TBuilder : EntityBuilderBase<TEntity>
        where TEntity : class
    {
        customization?.Invoke(builder);
        return builder;
    }

    /// <summary>
    /// Conditionally set a value on a builder.
    /// Only applies the setter if the value is not null.
    /// </summary>
    public static TBuilder WithOptional<TBuilder, TValue>(
        this TBuilder builder,
        TValue? value,
        Func<TBuilder, TValue, TBuilder> setter)
    {
        if (value != null)
        {
            return setter(builder, value);
        }
        return builder;
    }
}