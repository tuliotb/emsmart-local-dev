using System.Text.Json;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EMSmart.Seeder.Specs;

internal static class EntitySchema
{
    private sealed record Entry(string ModelName, string Entity, string? Table, object? Schema);

    public static object Describe(string name)
    {
        var indexPath = Environment.GetEnvironmentVariable("EMSEEDER_SCHEMA_INDEX");
        if (File.Exists(indexPath))
        {
            using var stream = File.OpenRead(indexPath!);
            using var index = JsonDocument.Parse(stream);
            var entries = index.RootElement.EnumerateArray().Select(element => new Entry(
                element.GetProperty("modelName").GetString()!, element.GetProperty("entity").GetString()!,
                element.GetProperty("table").GetString(), element.GetProperty("schema"))).ToArray();
            return Resolve(entries, name)?.Schema is JsonElement schema ? schema.Clone() : throw UnknownEntity(entries, name);
        }

        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=schema-only");
        using var services = provider;
        var model = db.Model;
        var entity = ModelGraphEngine.FindEntityType(model, name);
        if (entity is not null)
        {
            return Describe(entity);
        }
        throw UnknownEntity(model.GetEntityTypes().Select(type => new Entry(type.Name, type.ClrType.Name, type.GetTableName(), null)), name);
    }

    public static object Search(string query)
    {
        var trimmed = query.Trim();
        var entries = LoadEntries();
        var matches = entries
            .Where(entry =>
                entry.Entity.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (entry.Table is not null && entry.Table.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(entry =>
                string.Equals(entry.Entity, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.Table, trimmed, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(entry =>
                entry.Entity.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (entry.Table is not null && entry.Table.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(entry => entry.Entity, StringComparer.Ordinal)
            .Select(entry => new { entity = entry.Entity, table = entry.Table })
            .ToArray();
        return new { query = trimmed, count = matches.Length, entities = matches };
    }

    private static Entry[] LoadEntries()
    {
        var indexPath = Environment.GetEnvironmentVariable("EMSEEDER_SCHEMA_INDEX");
        if (File.Exists(indexPath))
        {
            using var stream = File.OpenRead(indexPath!);
            using var index = JsonDocument.Parse(stream);
            return index.RootElement.EnumerateArray().Select(element => new Entry(
                element.GetProperty("modelName").GetString()!, element.GetProperty("entity").GetString()!,
                element.GetProperty("table").GetString(), element.GetProperty("schema").Clone())).ToArray();
        }

        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=schema-only");
        using var services = provider;
        return db.Model.GetEntityTypes().Select(type =>
            new Entry(type.Name, type.ClrType.Name, type.GetTableName(), null)).ToArray();
    }

    public static object BuildIndex()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=schema-only");
        using var services = provider;
        return db.Model.GetEntityTypes().Select(type =>
            new Entry(type.Name, type.ClrType.Name, type.GetTableName(), Describe(type))).ToArray();
    }

    private static Entry? Resolve(IEnumerable<Entry> entries, string name)
    {
        var matches = entries.Where(entry =>
            string.Equals(entry.Entity, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.ModelName, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Table, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new SeedValidationException("resolve_entity", name, null,
                $"Entity name '{name}' is ambiguous.", "Use the fully qualified model name.")
        };
    }

    private static SeedValidationException UnknownEntity(IEnumerable<Entry> entries, string name)
    {
        var matches = entries.Select(entry => (Name: entry.Entity,
                Distance: Math.Min(Distance(name, entry.Entity), Distance(name, entry.Table ?? entry.Entity))))
            .OrderBy(match => match.Distance).ThenBy(match => match.Name, StringComparer.Ordinal)
            .Select(match => match.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(5);
        return new SeedValidationException("inspect_schema", name, null, $"Entity '{name}' is not in the EF Core model.",
            $"Closest matches: {string.Join(", ", matches)}.", "unknown_entity");
    }

    private static object Describe(IEntityType entity)
    {
        var table = entity.GetTableName();
        var storeObject = table is not null
            ? StoreObjectIdentifier.Table(table, entity.GetSchema())
            : entity.GetViewName() is { } view ? StoreObjectIdentifier.View(view, entity.GetViewSchema()) : (StoreObjectIdentifier?)null;
        return new
        {
            entity = entity.ClrType.Name,
            table,
            primaryKey = entity.FindPrimaryKey()?.Properties.Select(property => property.Name).ToArray() ?? [],
            properties = entity.GetProperties().OrderBy(property => property.Name, StringComparer.Ordinal).Select(property =>
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                return new
                {
                    name = property.Name,
                    column = storeObject is { } store ? property.GetColumnName(store) : property.GetColumnBaseName(),
                    type = type.Name,
                    required = !property.IsNullable,
                    maxLength = property.GetMaxLength(),
                    enumValues = type.IsEnum ? Enum.GetNames(type) : []
                };
            }).ToArray(),
            foreignKeys = entity.GetForeignKeys().Select(key => new
            {
                properties = key.Properties.Select(property => property.Name).ToArray(),
                principalEntity = key.PrincipalEntityType.ClrType.Name,
                required = key.IsRequired
            }).ToArray()
        };
    }

    private static int Distance(string left, string right)
    {
        left = left.Replace("_", "").ToUpperInvariant();
        right = right.Replace("_", "").ToUpperInvariant();
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[previous.Length];
        for (var i = 0; i < left.Length; i++)
        {
            current[0] = i + 1;
            for (var j = 0; j < right.Length; j++)
            {
                var replace = previous[j] + (left[i] == right[j] ? 0 : 1);
                current[j + 1] = Math.Min(replace, Math.Min(current[j], previous[j + 1]) + 1);
            }
            (current, previous) = (previous, current);
        }
        return previous[^1];
    }
}
