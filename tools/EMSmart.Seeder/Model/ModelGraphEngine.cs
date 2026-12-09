using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EMSmart.Seeder.Model;

public sealed class ModelGraphEngine(SeedContext context)
{
    private static readonly JsonSerializerOptions ValueOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static readonly MethodInfo QueryMethod = typeof(ModelGraphEngine)
        .GetMethod(nameof(QueryAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private DbContext Db => context.DbContext;

    public static IEntityType? FindEntityType(IModel model, string name)
    {
        var matches = model.GetEntityTypes().Where(type =>
            string.Equals(type.ClrType.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.GetTableName(), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new SeedValidationException("resolve_entity", name, null,
                $"Entity name '{name}' is ambiguous.", "Use the fully qualified model name.")
        };
    }

    public IEntityType ResolveEntityType(string name) => FindEntityType(Db.Model, name)
        ?? throw new SeedValidationException("resolve_entity", name, null,
            $"Entity '{name}' is not in the EF Core model.", "Use a mapped CLR type or table name.");

    public Task<object> CreateEntityAsync(string entityNameOrClrName,
        Dictionary<string, JsonElement>? overrides = null,
        Dictionary<string, object>? linkedEntities = null, CancellationToken ct = default)
    {
        return CreateAsync(ResolveEntityType(entityNameOrClrName), overrides, linkedEntities, [], ct);
    }

    public void ValidateOverrides(IEntityType type, IReadOnlyDictionary<string, JsonElement>? overrides)
    {
        ReadOverrides(type, overrides);
    }

    internal void ValidateEntitySpec(string name, IReadOnlyDictionary<string, JsonElement>? values,
        IEnumerable<string> foreignKeyNames)
    {
        var type = ResolveEntityType(name);
        CheckWritable(type);
        ValidateOverrides(type, values);
        var validNames = type.GetForeignKeys().SelectMany(fk =>
            fk.Properties.Select(property => property.Name).Append(fk.DependentToPrincipal?.Name))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var nameForLink in foreignKeyNames)
        {
            if (!validNames.Contains(nameForLink))
            {
                throw new SeedValidationException("validate_link", type.ClrType.Name, nameForLink,
                    $"Unknown foreign key or navigation '{nameForLink}'. Valid names: {string.Join(", ", validNames.Order())}.");
            }
        }
    }

    public void ApplyOverrides(object entity, IReadOnlyDictionary<string, JsonElement>? overrides)
    {
        var entry = Db.Entry(entity);
        foreach (var (property, value) in ReadOverrides(entry.Metadata, overrides))
        {
            if (property.IsKey())
            {
                throw Invalid(entry.Metadata, property, "An existing entity's key cannot be overridden.");
            }

            entry.Property(property.Name).CurrentValue = value;
        }
        ValidateEntry(entry);
    }

    internal async Task<object?> FindEntityAsync(string name, Dictionary<string, JsonElement>? overrides,
        Dictionary<string, object> links, CancellationToken ct)
    {
        var type = ResolveEntityType(name);
        var values = ReadOverrides(type, overrides);
        foreach (var fk in type.GetForeignKeys())
        {
            if (GetLinkedParent(type, fk, links) is { } parent)
            {
                foreach (var (property, value) in ForeignKeyValues(fk, parent))
                {
                    values.TryAdd(property, value);
                }
            }
        }

        // Generic entities can be matched by a mapped key or an entire unique index.
        foreach (var key in type.GetKeys().Select(key => key.Properties)
                     .Concat(type.GetIndexes().Where(index => index.IsUnique).Select(index => index.Properties)))
        {
            if (key.All(property => values.TryGetValue(property, out var value) && value is not null))
            {
                var match = await FindAsync(type, key.ToDictionary(property => property, property => values[property]), ct);
                if (match is not null)
                {
                    return match;
                }
            }
        }

        // Some unique indexes, such as Location's or Label's name, were created in SQL
        // and have no EF index metadata. Match all explicit values first; if that misses
        // on a named entity not owned by an Encounter, fall back to Name (keeping any
        // supplied Provider scope) so Append/Upsert with extra attributes does not hit 23505.
        if ((links.Count > 0 || values.Any(pair => pair.Value is string && pair.Key.Name.EndsWith("Name", StringComparison.Ordinal))) &&
            values.Count > 0)
        {
            var exact = await FindAsync(type, values, ct);
            if (exact is not null)
            {
                return exact;
            }
        }

        var nameProperty = values.Keys.FirstOrDefault(property => property.Name == "Name" && values[property] is string);
        var hasEncounterLink = links.Values.Any(parent => parent is EMSmartApi.Domain.Entities.Encounter) ||
            type.GetForeignKeys().Any(fk => fk.PrincipalEntityType.ClrType == typeof(EMSmartApi.Domain.Entities.Encounter) &&
                fk.Properties.Any(values.ContainsKey));
        if (nameProperty is not null && !hasEncounterLink)
        {
            var criteria = new Dictionary<IProperty, object?> { [nameProperty] = values[nameProperty] };
            foreach (var fk in type.GetForeignKeys())
            {
                foreach (var property in fk.Properties)
                {
                    if (values.TryGetValue(property, out var value) && value is not null)
                    {
                        criteria[property] = value;
                    }
                }
            }
            return await FindAsync(type, criteria, ct);
        }

        return null;
    }

    private async Task<object> CreateAsync(IEntityType type, Dictionary<string, JsonElement>? overrides,
        Dictionary<string, object>? links, HashSet<IEntityType> path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CheckWritable(type);
        if (!path.Add(type))
        {
            throw new SeedValidationException("resolve_foreign_key", type.ClrType.Name, null,
                $"Required foreign key cycle reaches '{type.ClrType.Name}'.", "Link an existing row or supply its foreign key.");
        }

        try
        {
            var supplied = ReadOverrides(type, overrides);
            var entity = Activator.CreateInstance(type.ClrType)
                ?? throw new SeedValidationException("create_entity", type.ClrType.Name, null, "No accessible constructor.");
            var entry = Db.Entry(entity);
            foreach (var (property, value) in supplied)
            {
                entry.Property(property.Name).CurrentValue = value;
            }

            return await CompleteAndSaveAsync(type, entity, supplied, links, path, ct);
        }
        finally
        {
            path.Remove(type);
        }
    }

    /// <summary>
    /// Inserts a typed entity. Values already set on it are kept; missing required
    /// columns and required parents are filled from the EF model, as for generic entities.
    /// </summary>
    public async Task<T> InsertAsync<T>(T entity, IReadOnlyDictionary<string, JsonElement>? overrides = null,
        CancellationToken ct = default) where T : class
    {
        var type = Db.Model.FindEntityType(typeof(T)) ?? ResolveEntityType(typeof(T).Name);
        CheckWritable(type);
        var entry = Db.Entry(entity);
        var explicitOverrides = ReadOverrides(type, overrides);
        foreach (var (property, value) in explicitOverrides)
        {
            if (property.IsKey())
            {
                throw Invalid(type, property, "A key cannot be overridden.");
            }
            entry.Property(property.Name).CurrentValue = value;
        }
        var supplied = type.GetProperties()
            .Where(property => explicitOverrides.ContainsKey(property) ||
                (!property.IsShadowProperty() && !IsUnset(property, entry.Property(property.Name).CurrentValue)))
            .ToDictionary(property => property, property => entry.Property(property.Name).CurrentValue);
        foreach (var (property, value) in supplied)
        {
            ValidateValue(type, property, value);
        }
        return (T)await CompleteAndSaveAsync(type, entity, supplied, null, [type], ct);
    }

    private async Task<object> CompleteAndSaveAsync(IEntityType type, object entity, Dictionary<IProperty, object?> supplied,
        Dictionary<string, object>? links, HashSet<IEntityType> path, CancellationToken ct)
    {
        var entry = Db.Entry(entity);
        var foreignKeys = type.GetForeignKeys().ToArray();
        foreach (var fk in foreignKeys)
        {
            var parent = GetLinkedParent(type, fk, links);
            var specified = fk.Properties.Where(supplied.ContainsKey).ToArray();
            if (specified.Length == fk.Properties.Count || specified.Any(property => supplied[property] is null))
            {
                if (parent is not null)
                {
                    foreach (var (property, value) in ForeignKeyValues(fk, parent))
                    {
                        if (supplied.TryGetValue(property, out var explicitValue) && !Equals(value, explicitValue))
                        {
                            throw Invalid(type, property, "The linked row conflicts with the supplied foreign key.");
                        }
                    }
                }
                continue;
            }
            if (parent is null && !fk.IsRequired)
            {
                continue;
            }
            if (specified.Length > 0 && parent is null)
            {
                var criteria = specified.ToDictionary(property =>
                    fk.PrincipalKey.Properties[fk.Properties.ToList().IndexOf(property)], property => supplied[property]);
                parent = await FindAsync(fk.PrincipalEntityType, criteria, ct)
                    ?? throw Invalid(type, specified[0], "The supplied foreign key values match no principal row.");
            }

            var principal = fk.PrincipalEntityType;
            parent ??= context.GetCached(principal.ClrType).FirstOrDefault();
            parent ??= await FindAsync(principal, new Dictionary<IProperty, object?>(), ct);
            parent ??= await CreateAsync(principal, null, links, path, ct);
            foreach (var (property, value) in ForeignKeyValues(fk, parent))
            {
                if (supplied.TryGetValue(property, out var explicitValue) && !Equals(value, explicitValue))
                {
                    throw Invalid(type, property, "The linked row conflicts with the supplied foreign key.");
                }
                entry.Property(property.Name).CurrentValue = value;
            }
        }

        var fkProperties = foreignKeys.SelectMany(fk => fk.Properties).ToHashSet();
        var generated = new HashSet<IProperty>();
        foreach (var property in type.GetProperties())
        {
            if (property.IsNullable || supplied.ContainsKey(property) || fkProperties.Contains(property) ||
                property.ValueGenerated == ValueGenerated.OnAddOrUpdate ||
                (property.GetDefaultValueSql() is not null && (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) != typeof(DateTime)) ||
                (property.IsKey() && property.ValueGenerated != ValueGenerated.Never))
            {
                continue;
            }
            if (IsUnset(property, entry.Property(property.Name).CurrentValue))
            {
                entry.Property(property.Name).CurrentValue = DefaultValue(type, property);
                generated.Add(property);
            }
        }

        if (entity is PatientCoverage coverage)
        {
            await PopulateApprovalReadyCoverageAsync(coverage, type, supplied, links, ct);
        }

        ValidateEntry(entry, added: true);
        await EnsureUniqueDefaultsAsync(entry, generated, ct);
        Db.Add(entity);
        await Db.SaveChangesAsync(ct);
        context.Register(entity);
        return entity;
    }

    // E2's ValidatePatientPayorsForApprovedEncounter and Angular's Encounter Coverage form require subscriber
    // demographics, payor type, and coverage type on every PatientCoverage when an encounter is saved in Approved.
    // Fill unset fields from the owning patient and payor while keeping explicit overrides.
    private async Task PopulateApprovalReadyCoverageAsync(PatientCoverage coverage, IEntityType type,
        Dictionary<IProperty, object?> supplied, Dictionary<string, object>? links, CancellationToken ct)
    {
        var patient = links?.Values.OfType<Patient>().FirstOrDefault(p => p.Id == coverage.PatientId)
            ?? Db.Set<Patient>().Local.FirstOrDefault(p => p.Id == coverage.PatientId)
            ?? (coverage.PatientId > 0 ? await Db.Set<Patient>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == coverage.PatientId, ct) : null);
        var payor = links?.Values.OfType<Payor>().FirstOrDefault(p => p.Id == coverage.PayorId)
            ?? Db.Set<Payor>().Local.FirstOrDefault(p => p.Id == coverage.PayorId)
            ?? (coverage.PayorId > 0 ? await Db.Set<Payor>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == coverage.PayorId, ct) : null);

        bool WasSupplied(string propertyName) =>
            type.FindProperty(propertyName) is { } prop && supplied.ContainsKey(prop);

        if (!WasSupplied(nameof(PatientCoverage.Order)) && coverage.Order <= 0)
        {
            var maxOrder = coverage.PatientId > 0
                ? await Db.Set<PatientCoverage>().AsNoTracking()
                    .Where(c => c.PatientId == coverage.PatientId)
                    .Select(c => (int?)c.Order)
                    .MaxAsync(ct) ?? 0
                : 0;
            coverage.Order = maxOrder + 1;
        }
        if (!WasSupplied(nameof(PatientCoverage.PayorTypeId)) && coverage.PayorTypeId is null &&
            payor?.PayorTypeId is int payorTypeId and > 0)
        {
            coverage.PayorTypeId = payorTypeId;
        }
        if (!WasSupplied(nameof(PatientCoverage.CoverageType)) && coverage.CoverageType is null)
        {
            coverage.CoverageType = coverage.Order switch
            {
                1 => CoverageType.Primary,
                2 => CoverageType.Secondary,
                _ => CoverageType.Tertiary
            };
        }
        if (!WasSupplied(nameof(PatientCoverage.FirstName)) && string.IsNullOrEmpty(coverage.FirstName))
        {
            coverage.FirstName = !string.IsNullOrEmpty(patient?.FirstName) ? patient.FirstName : "Fixture";
        }
        if (!WasSupplied(nameof(PatientCoverage.LastName)) && string.IsNullOrEmpty(coverage.LastName))
        {
            coverage.LastName = !string.IsNullOrEmpty(patient?.LastName) ? patient.LastName : "Patient";
        }
        if (!WasSupplied(nameof(PatientCoverage.Gender)) && coverage.Gender is null)
        {
            coverage.Gender = patient?.Gender ?? Gender.Female;
        }
        if (!WasSupplied(nameof(PatientCoverage.BirthDate)) && coverage.BirthDate is null && patient?.BirthDate is { } birthDate)
        {
            coverage.BirthDate = birthDate;
        }
        if (!WasSupplied(nameof(PatientCoverage.Address1)) && string.IsNullOrEmpty(coverage.Address1))
        {
            coverage.Address1 = !string.IsNullOrEmpty(patient?.ResidenceAddress1) ? patient.ResidenceAddress1 : "100 Main Street";
        }
        if (!WasSupplied(nameof(PatientCoverage.City)) && string.IsNullOrEmpty(coverage.City))
        {
            coverage.City = !string.IsNullOrEmpty(patient?.ResidenceCity) ? patient.ResidenceCity : "Raleigh";
        }
        if (!WasSupplied(nameof(PatientCoverage.State)) && coverage.State is null)
        {
            coverage.State = patient?.ResidenceState ?? UsStateCode.NC;
        }
        if (!WasSupplied(nameof(PatientCoverage.ZipCode)) && string.IsNullOrEmpty(coverage.ZipCode))
        {
            coverage.ZipCode = !string.IsNullOrEmpty(patient?.ResidenceZipCode) ? patient.ResidenceZipCode : "27601";
        }
    }

    private async Task EnsureUniqueDefaultsAsync(EntityEntry entry, HashSet<IProperty> generated, CancellationToken ct)
    {
        var type = entry.Metadata;
        var candidates = type.GetIndexes().Where(index => index.IsUnique).Select(index => index.Properties)
            .Concat(type.GetKeys().Select(key => key.Properties))
            .Where(key => key.Any(IsGeneratedIdentifier)).ToArray();
        foreach (var key in candidates)
        {
            for (var attempt = 0; ; attempt++)
            {
                var criteria = key.ToDictionary(property => property, property => entry.Property(property.Name).CurrentValue);
                if (criteria.Values.Any(value => value is null) || await FindAsync(type, criteria, ct) is null)
                {
                    break;
                }
                if (attempt == 7)
                {
                    throw Invalid(type, key.First(IsGeneratedIdentifier), "Could not generate a unique value.", "Supply a unique value explicitly.");
                }

                foreach (var property in key.Where(IsGeneratedIdentifier))
                {
                    entry.Property(property.Name).CurrentValue = DefaultValue(type, property);
                }
            }
        }

        bool IsGeneratedIdentifier(IProperty property) =>
            generated.Contains(property) && entry.Property(property.Name).CurrentValue is string or Guid;
    }

    private static void CheckWritable(IEntityType type)
    {
        if (type.GetTableName() is null || type.FindPrimaryKey() is null || type.IsOwned() ||
            type.ClrType.IsAbstract || type.HasSharedClrType)
        {
            throw new SeedValidationException("create_entity", type.ClrType.Name, null,
                "This entity cannot be inserted independently.", "Use a concrete, keyed table entity.");
        }
    }

    private static Dictionary<IProperty, object?> ReadOverrides(IEntityType type,
        IReadOnlyDictionary<string, JsonElement>? overrides)
    {
        var properties = type.GetProperties().ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<IProperty, object?>();
        foreach (var (name, json) in overrides ?? new Dictionary<string, JsonElement>())
        {
            if (!properties.TryGetValue(name, out var property))
            {
                throw new SeedValidationException("validate_properties", type.ClrType.Name, name,
                    $"Unknown property '{name}'. Valid properties: {string.Join(", ", properties.Keys.Order())}.");
            }
            if (values.ContainsKey(property))
            {
                throw Invalid(type, property, "The property was supplied more than once.");
            }

            object? value;
            try
            {
                value = ConvertValue(property, json);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or OverflowException or NotSupportedException)
            {
                throw Invalid(type, property, $"Expected a value of type '{property.ClrType.Name}'.",
                    (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) is { IsEnum: true } enumType
                        ? $"Valid values: {string.Join(", ", Enum.GetNames(enumType))}." : null);
            }
            ValidateValue(type, property, value);
            values.Add(property, value);
        }
        return values;
    }

    private static object? ConvertValue(IProperty property, JsonElement json)
    {
        if (json.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (type == typeof(bool) && json.ValueKind == JsonValueKind.String)
        {
            return bool.Parse(json.GetString()!);
        }
        if (type == typeof(string) && property.GetColumnType() is "json" or "jsonb" &&
            json.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            return json.GetRawText();
        }

        var value = json.Deserialize(type, ValueOptions);
        if (type.IsEnum && !Enum.IsDefined(type, value!))
        {
            throw new FormatException();
        }
        return value is DateTime date ? NormalizeDate(property, date) : value;
    }

    private object DefaultValue(IEntityType type, IProperty property)
    {
        var clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (clrType == typeof(string))
        {
            if (property.GetColumnType() is "json" or "jsonb")
            {
                return "{}";
            }

            var unique = property.IsKey() || type.GetIndexes().Any(index => index.IsUnique && index.Properties.Contains(property));
            var value = unique ? NewGuid().ToString("N") : $"Seed {type.ClrType.Name} {property.Name}";
            return value[..Math.Min(value.Length, property.GetMaxLength() ?? value.Length)];
        }
        if (clrType == typeof(DateTime))
        {
            return NormalizeDate(property, context.Now);
        }
        if (clrType == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(context.Now);
        }
        if (clrType == typeof(DateOnly))
        {
            return DateOnly.FromDateTime(context.Now);
        }
        if (clrType == typeof(TimeOnly))
        {
            return TimeOnly.FromDateTime(context.Now);
        }
        if (clrType == typeof(Guid))
        {
            return NewGuid();
        }
        if (clrType == typeof(JsonDocument))
        {
            return JsonDocument.Parse("{}");
        }
        if (clrType == typeof(JsonElement))
        {
            return JsonSerializer.SerializeToElement(new { });
        }
        if (clrType.IsArray)
        {
            return Array.CreateInstance(clrType.GetElementType()!, 0);
        }
        if (clrType.IsEnum)
        {
            // 'None' placeholders are usually missing from the Postgres enum type.
            var names = Enum.GetNames(clrType);
            return Enum.Parse(clrType, names.FirstOrDefault(name => name != "None") ?? names[0]);
        }
        if (clrType.IsValueType)
        {
            return Activator.CreateInstance(clrType)!;
        }
        if (clrType.GetConstructor(Type.EmptyTypes) is not null)
        {
            return Activator.CreateInstance(clrType)!;
        }
        throw Invalid(type, property, $"No default is available for '{clrType.Name}'.", "Supply a JSON value.");
    }

    private Guid NewGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        context.Random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static DateTime NormalizeDate(IProperty property, DateTime date) =>
        property.GetColumnType()?.ToLowerInvariant() is "timestamp with time zone" or "timestamptz"
            ? date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc)
            : DateTime.SpecifyKind(date, DateTimeKind.Unspecified);

    private static bool IsUnset(IProperty property, object? value) => value is null or "" ||
        (property.ClrType.IsValueType && Equals(value, Activator.CreateInstance(property.ClrType)));

    private static object? GetLinkedParent(IEntityType type, IForeignKey fk, Dictionary<string, object>? links)
    {
        if (links is null)
        {
            return null;
        }

        var match = links.FirstOrDefault(link =>
            fk.Properties.Any(property => string.Equals(property.Name, link.Key, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(fk.DependentToPrincipal?.Name, link.Key, StringComparison.OrdinalIgnoreCase)).Value;
        if (match is not null && !fk.PrincipalEntityType.ClrType.IsInstanceOfType(match))
        {
            throw Invalid(type, fk.Properties[0], $"The link must target '{fk.PrincipalEntityType.ClrType.Name}'.");
        }
        if (match is not null)
        {
            return match;
        }

        var candidates = links.Values.Where(fk.PrincipalEntityType.ClrType.IsInstanceOfType)
            .Distinct(ReferenceEqualityComparer.Instance).ToArray();
        if (candidates.Length > 1)
        {
            throw Invalid(type, fk.Properties[0], "More than one linked row matches.", "Use the foreign key or navigation name to select the link.");
        }
        return candidates.SingleOrDefault();
    }

    private IEnumerable<(IProperty Property, object? Value)> ForeignKeyValues(IForeignKey fk, object parent)
    {
        var parentEntry = Db.Entry(parent);
        return fk.Properties.Zip(fk.PrincipalKey.Properties,
            (property, principal) => (property, parentEntry.Property(principal.Name).CurrentValue));
    }

    private Task<object?> FindAsync(IEntityType type, IReadOnlyDictionary<IProperty, object?> criteria, CancellationToken ct) =>
        (Task<object?>)QueryMethod.MakeGenericMethod(type.ClrType).Invoke(this, [type, criteria, ct])!;

    private async Task<object?> QueryAsync<TEntity>(IEntityType type,
        IReadOnlyDictionary<IProperty, object?> criteria, CancellationToken ct) where TEntity : class
    {
        if (type.IsOwned() || type.FindPrimaryKey() is not { } key)
        {
            return null;
        }

        IQueryable<TEntity> query = type.HasSharedClrType ? Db.Set<TEntity>(type.Name) : Db.Set<TEntity>();
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        foreach (var (property, value) in criteria)
        {
            var comparison = Expression.Equal(
                Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], entity, Expression.Constant(property.Name)),
                value is null ? Expression.Constant(null, property.ClrType) :
                    Expression.Convert(Expression.Constant(value), property.ClrType));
            query = query.Where(Expression.Lambda<Func<TEntity, bool>>(comparison, entity));
        }

        var first = true;
        foreach (var property in key.Properties)
        {
            var selector = Expression.Lambda(Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType],
                entity, Expression.Constant(property.Name)), entity);
            query = query.Provider.CreateQuery<TEntity>(Expression.Call(typeof(Queryable),
                first ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy),
                [typeof(TEntity), property.ClrType], query.Expression, Expression.Quote(selector)));
            first = false;
        }
        return await query.FirstOrDefaultAsync(ct);
    }

    private static void ValidateEntry(EntityEntry entry, bool added = false)
    {
        foreach (var property in entry.Metadata.GetProperties())
        {
            var value = entry.Property(property.Name).CurrentValue;
            if (property.ValueGenerated != ValueGenerated.Never && (value is null || (added && property.IsKey())))
            {
                continue;
            }

            ValidateValue(entry.Metadata, property, value);
            if (added && !property.IsNullable && property.IsForeignKey() && IsUnset(property, value))
            {
                throw Invalid(entry.Metadata, property, "A required foreign key has no value.", "Supply a key or link the principal entity.");
            }
        }
    }

    private static void ValidateValue(IEntityType type, IProperty property, object? value)
    {
        if (value is null && !property.IsNullable)
        {
            throw Invalid(type, property, "A value is required.");
        }
        if (value is string text && property.GetMaxLength() is int max && text.Length > max)
        {
            throw Invalid(type, property, $"The value is longer than the maximum length of {max}.");
        }
    }

    private static SeedValidationException Invalid(IEntityType type, IProperty property, string message, string? hint = null) =>
        new("validate_properties", type.ClrType.Name, property.Name, message, hint);
}
