using System.Text.Json;
using System.Text.Json.Serialization;

namespace EMSmart.Seeder.Specs;

public sealed record SeedSpec
{
    public required string Key { get; init; }
    /// <summary>Shown by <c>list</c> for built-in scenarios.</summary>
    public string? Description { get; init; }
    public ProviderSpec? Provider { get; init; }
    public PayorSpec? Payor { get; init; }
    public PatientSpec? Patient { get; init; }
    public IReadOnlyList<EncounterSpec> Encounters { get; init; } = [];
    public IReadOnlyList<EntitySpec> Entities { get; init; } = [];
}

/// <summary><c>Properties</c> sets mapped Provider columns, such as isAcceptingMileageOnlyCharges, on a created or reused provider. Accepts either an object or a string provider name shorthand.</summary>
[JsonConverter(typeof(ProviderSpecConverter))]
public sealed record ProviderSpec(string? Name = null, string? State = null, string? Npi = null, string? Ein = null, string? Alias = null,
    Dictionary<string, JsonElement>? Properties = null);
/// <summary><c>Properties</c> sets mapped Payor columns, such as isFractionalMileageAccepted, on a created or reused payor. Accepts either an object or a string payor name shorthand.</summary>
[JsonConverter(typeof(PayorSpecConverter))]
public sealed record PayorSpec(string? Name = null, string? Alias = null, string? State = null,
    Dictionary<string, JsonElement>? Properties = null);
public sealed record PatientSpec(string? FirstName = null, string? LastName = null, DateOnly? DateOfBirth = null,
    int? Age = null, string? Gender = null, string? State = null, string? Ssn = null);

public sealed record EncounterSpec
{
    public string? Key { get; init; }
    public string? LevelOfService { get; init; }
    public string? Status { get; init; }
    public string? ResponseType { get; init; }
    public string? Track { get; init; }
    public string? Step { get; init; }
    public DateOnly? DateOfService { get; init; }
    public string? EncounterNumber { get; init; }
    public decimal? Mileage { get; init; }
    public string? ChiefComplaint { get; init; }
    public ProviderSpec? Provider { get; init; }
    public PayorSpec? Payor { get; init; }
    public IReadOnlyList<PayorSpec> Payors { get; init; } = [];
    public PatientSpec? Patient { get; init; }
    public IReadOnlyList<NoteSpec> Notes { get; init; } = [];
    public IReadOnlyList<string> Diagnoses { get; init; } = [];
    public IReadOnlyList<ChargeSpec> Charges { get; init; } = [];
    public IReadOnlyList<CreditSpec> Credits { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public Dictionary<string, JsonElement>? Properties { get; init; }
}

public sealed record NoteSpec
{
    public required string Body { get; init; }
    public string? Category { get; init; }
    public bool IsPinned { get; init; }
}

public sealed record ChargeSpec
{
    public string? Key { get; init; }
    public required string Hcpcs { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? UnitPrice { get; init; }
    public string? Status { get; init; }
}

public sealed record CreditSpec
{
    public required decimal Amount { get; init; }
    public string? Type { get; init; }
    public string? Description { get; init; }
    public string? Status { get; init; }
    public string? ChargeKey { get; init; }
    public PayorSpec? Payor { get; init; }
    public IReadOnlyList<string> DenialCodes { get; init; } = [];
}

public sealed record EntitySpec
{
    public required string Type { get; init; }
    public string? Key { get; init; }
    public JsonElement LinkTo { get; init; }
    public Dictionary<string, JsonElement>? Values { get; init; }
}

internal sealed class PayorSpecConverter : JsonConverter<PayorSpec>
{
    public override PayorSpec? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }
        if (reader.TokenType == JsonTokenType.String)
        {
            return new PayorSpec(Name: reader.GetString());
        }
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected a payor name string (e.g. \"MEDICARE\") or a payor object ({ \"name\": \"MEDICARE\" }).");
        }

        string? name = null, alias = null, state = null;
        Dictionary<string, JsonElement>? properties = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var propertyName = reader.GetString()!;
            reader.Read();
            switch (propertyName.ToLowerInvariant())
            {
                case "name":
                    name = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "alias":
                    alias = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "state":
                    state = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "properties":
                    properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>?>(ref reader, options);
                    break;
                default:
                    throw new JsonException($"The JSON property '{propertyName}' could not be mapped to PayorSpec. Allowed fields: name, alias, state, properties.");
            }
        }
        return new PayorSpec(name, alias, state, properties);
    }

    public override void Write(Utf8JsonWriter writer, PayorSpec value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Name is not null)
        {
            writer.WriteString("name", value.Name);
        }
        if (value.Alias is not null)
        {
            writer.WriteString("alias", value.Alias);
        }
        if (value.State is not null)
        {
            writer.WriteString("state", value.State);
        }
        if (value.Properties is not null)
        {
            writer.WritePropertyName("properties");
            JsonSerializer.Serialize(writer, value.Properties, options);
        }
        writer.WriteEndObject();
    }
}

internal sealed class ProviderSpecConverter : JsonConverter<ProviderSpec>
{
    public override ProviderSpec? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }
        if (reader.TokenType == JsonTokenType.String)
        {
            return new ProviderSpec(Name: reader.GetString());
        }
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected a provider name string (e.g. \"Alpha EMS\") or a provider object ({ \"name\": \"Alpha EMS\" }).");
        }

        string? name = null, state = null, npi = null, ein = null, alias = null;
        Dictionary<string, JsonElement>? properties = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var propertyName = reader.GetString()!;
            reader.Read();
            switch (propertyName.ToLowerInvariant())
            {
                case "name":
                    name = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "state":
                    state = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "npi":
                    npi = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "ein":
                    ein = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "alias":
                    alias = JsonSerializer.Deserialize<string?>(ref reader, options);
                    break;
                case "properties":
                    properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>?>(ref reader, options);
                    break;
                default:
                    throw new JsonException($"The JSON property '{propertyName}' could not be mapped to ProviderSpec. Allowed fields: name, state, npi, ein, alias, properties.");
            }
        }
        return new ProviderSpec(name, state, npi, ein, alias, properties);
    }

    public override void Write(Utf8JsonWriter writer, ProviderSpec value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Name is not null)
        {
            writer.WriteString("name", value.Name);
        }
        if (value.State is not null)
        {
            writer.WriteString("state", value.State);
        }
        if (value.Npi is not null)
        {
            writer.WriteString("npi", value.Npi);
        }
        if (value.Ein is not null)
        {
            writer.WriteString("ein", value.Ein);
        }
        if (value.Alias is not null)
        {
            writer.WriteString("alias", value.Alias);
        }
        if (value.Properties is not null)
        {
            writer.WritePropertyName("properties");
            JsonSerializer.Serialize(writer, value.Properties, options);
        }
        writer.WriteEndObject();
    }
}
