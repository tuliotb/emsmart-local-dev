using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EMSmart.Seeder.Model;
using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;

namespace EMSmart.Seeder.Specs;

public static class SpecValidator
{
    internal const string IdentityPrefix = "SEED-SPEC-";
    internal const string IdentitySeparator = ":";
    internal const string PinTagPrefix = "seed-note-pin-";
    internal const string BadDebtBalanceProperty = "BadDebtBalance";
    internal const string BadDebtBalanceTag = "seed-bad-debt-balance";
    internal const decimal DefaultChargeUnitPrice = 250.00m;
    private static readonly Dictionary<string, string> _payorTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Medicare"] = "Medicare",
        ["Medicaid"] = "Medicaid",
        ["SelfPay"] = "Self-Pay",
        // The payor type's own name is accepted too.
        ["Self-Pay"] = "Self-Pay",
        ["Commercial"] = "Commercial"
    };
    private static readonly HashSet<string> EncounterIdentityProperties =
        new([nameof(Encounter.Id), nameof(Encounter.LegacyAccountId), nameof(Encounter.LegacySystem)], StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static SeedSpec Parse(string json, ModelGraphEngine? engine = null)
    {
        SeedSpec spec;
        try
        {
            spec = JsonSerializer.Deserialize<SeedSpec>(json, Options)
                ?? throw Error("spec", "Expected a JSON object.");
        }
        catch (JsonException ex)
        {
            var isEntitySpec = (ex.Path?.Contains(".entities[", StringComparison.OrdinalIgnoreCase) ?? false) ||
                ex.Message.Contains("EntitySpec", StringComparison.Ordinal);
            var hint = isEntitySpec
                ? "Each entry in 'entities' uses: { \"type\": \"<EntityName>\", \"key\": \"<optional>\", \"linkTo\": \"<ref or {fk:ref}>\", \"values\": { ... } }. Run 'e2 seed-schema --json' for full spec syntax."
                : "Check field names and JSON types with 'e2 seed-schema --json' (or 'e2 seed-schema --entity <Name> --json' for entity columns).";
            throw Error(ex.Path ?? "spec", ex.Message, hint: hint);
        }

        ValidateKey(spec.Key, "key");
        ValidateProvider(spec.Provider, "provider", engine);
        ValidatePayor(spec.Payor, "payor", engine);
        ValidatePatient(spec.Patient, "patient");
        if (spec.Encounters is null || spec.Entities is null)
        {
            throw Error("encounters/entities", "Expected arrays.");
        }
        if (spec.Encounters.Count == 0 && spec.Entities.Count == 0 &&
            spec.Provider is null && spec.Payor is null && spec.Patient is null)
        {
            throw Error("encounters/entities", "Supply a provider, payor, patient, encounter or generic entity.");
        }
        if (spec.Description is { Length: > 500 })
        {
            throw Error("description", "Use at most 500 characters.");
        }
        if (IdentityPrefix.Length + spec.Key.Length > 32)
        {
            throw Error("key", $"Maximum length is {32 - IdentityPrefix.Length}.",
                hint: $"Shorten 'key' to at most {32 - IdentityPrefix.Length} characters (for example 'am21776-fixture').");
        }

        var reserved = new HashSet<string>(["provider", "patient", "payor", "encounter"], StringComparer.OrdinalIgnoreCase);
        var links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (spec.Encounters.Count > 0 || spec.Provider is not null)
        {
            links.Add("provider");
        }
        if (spec.Encounters.Count > 0 || spec.Patient is not null)
        {
            links.Add("patient");
        }
        if (spec.Encounters.Count > 0 || spec.Payor is not null)
        {
            links.Add("payor");
        }
        if (spec.Encounters.Count == 1)
        {
            links.Add("encounter");
        }
        for (var i = 0; i < spec.Encounters.Count; i++)
        {
            var path = $"encounters[{i}]";
            var encounter = spec.Encounters[i] ?? throw Error(path, "Expected an encounter object.");
            var key = GetEncounterKey(encounter, i);
            ValidateKey(key, $"{path}.key");
            if (reserved.Contains(key) || !links.Add(key))
            {
                throw Error($"{path}.key", $"The key '{key}' is already in use or reserved.");
            }
            links.Add($"{key}.provider");
            links.Add($"{key}.payor");
            links.Add($"{key}.patient");
            if (Identity(spec.Key, encounter, i).Length > 32)
            {
                throw Error($"{path}.key", "The full seed identity exceeds 32 characters. Shorten the spec or encounter key.",
                    hint: "Full identity is 'SEED-SPEC-<specKey>:<encounterKey>' (max 32 chars total, so specKey + encounterKey must be at most 21 chars, or 13 to leave room for the --mode append suffix).");
            }
            ValidateEnum<EncounterStatus>(encounter.Status, $"{path}.status");
            ValidateProvider(encounter.Provider, $"{path}.provider", engine);
            ValidatePayor(encounter.Payor, $"{path}.payor", engine);
            ValidatePatient(encounter.Patient, $"{path}.patient");
            if (encounter.Mileage < 0)
            {
                throw Error($"{path}.mileage", "Mileage must be nonnegative.");
            }
            if (encounter.Notes is null || encounter.Diagnoses is null || encounter.Charges is null ||
                encounter.Credits is null || encounter.Payors is null || encounter.Tags is null)
            {
                throw Error(path, "Notes, diagnoses, charges, credits, payors and tags must be arrays.");
            }
            if (encounter.Payor is not null && encounter.Payors.Count > 0)
            {
                throw Error($"{path}.payors", "Specify either 'payor' or 'payors' on an encounter, not both.");
            }
            for (var p = 0; p < encounter.Payors.Count; p++)
            {
                var payorSpec = encounter.Payors[p] ?? throw Error($"{path}.payors[{p}]", "Expected a payor object.");
                ValidatePayor(payorSpec, $"{path}.payors[{p}]", engine);
            }
            if (encounter.Notes.Any(note => string.IsNullOrWhiteSpace(note?.Body)))
            {
                throw Error($"{path}.notes", "Each note needs a nonempty body.");
            }
            if (encounter.Diagnoses.Any(string.IsNullOrWhiteSpace))
            {
                throw Error($"{path}.diagnoses", "Each diagnosis needs a code or description.");
            }
            var chargeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < encounter.Charges.Count; j++)
            {
                var charge = encounter.Charges[j];
                if (charge is null || string.IsNullOrWhiteSpace(charge.Hcpcs) ||
                    charge.Hcpcs.Length > 5 || charge.Quantity is <= 0 or > int.MaxValue ||
                    charge.UnitPrice is < 0 or > 21474836.47m ||
                    ChargeQuantity(charge) <= 0 ||
                    (charge.UnitPrice ?? DefaultChargeUnitPrice) * ChargeQuantity(charge) > 21474836.47m ||
                    (charge.UnitPrice is decimal price && decimal.Round(price, 2) != price))
                {
                    throw Error($"{path}.charges", "Each charge needs an HCPCS code of up to five characters, positive quantity, and a nonnegative price in dollars and cents.");
                }
                if (charge.Key is not null)
                {
                    ValidateKey(charge.Key, $"{path}.charges[{j}].key");
                    if (!chargeKeys.Add(charge.Key))
                    {
                        throw Error($"{path}.charges[{j}].key", $"Duplicate charge key '{charge.Key}'.");
                    }
                }
                ValidateEnum<EncounterTransactionStatus>(charge.Status, $"{path}.charges[{j}].status");
            }
            if (encounter.Credits.Count > 0 && encounter.Charges.Count == 0)
            {
                throw Error($"{path}.credits", "Credits require at least one charge on the encounter.");
            }
            for (var c = 0; c < encounter.Credits.Count; c++)
            {
                var credit = encounter.Credits[c];
                if (credit is null || credit.Amount <= 0 || credit.Amount > 21474836.47m ||
                    decimal.Round(credit.Amount, 2) != credit.Amount)
                {
                    throw Error($"{path}.credits[{c}].amount", "Each credit needs a positive amount in dollars and cents.");
                }
                ValidateEnum<CreditAdjustmentType>(credit.Type, $"{path}.credits[{c}].type");
                ValidateEnum<EncounterTransactionStatus>(credit.Status, $"{path}.credits[{c}].status");
                ValidatePayor(credit.Payor, $"{path}.credits[{c}].payor", engine);
                if (credit.Description is { } desc && (string.IsNullOrWhiteSpace(desc) || desc.Length > 32))
                {
                    throw Error($"{path}.credits[{c}].description", "Credit description must be 1 to 32 characters.");
                }
                if (credit.ChargeKey is { } chargeKey && !chargeKeys.Contains(chargeKey))
                {
                    throw Error($"{path}.credits[{c}].chargeKey", $"Unknown chargeKey '{chargeKey}'. Declare a matching key on an encounter charge.");
                }
                if (credit.DenialCodes is null || credit.DenialCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 16))
                {
                    throw Error($"{path}.credits[{c}].denialCodes", "Denial codes must be an array of 1 to 16 character codes.");
                }
            }
            if (encounter.Tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Length > 128 ||
                    tag.StartsWith(PinTagPrefix, StringComparison.OrdinalIgnoreCase) ||
                    tag.Equals(BadDebtBalanceTag, StringComparison.OrdinalIgnoreCase)))
            {
                throw Error($"{path}.tags", "Each tag needs a name of up to 128 characters. The seed-note-pin- prefix and seed-bad-debt-balance tag are reserved.");
            }
            if (encounter.Properties is { } properties)
            {
                foreach (var property in properties.Keys.Where(EncounterIdentityProperties.Contains))
                {
                    throw Error($"{path}.properties.{property}", "The Seeder owns this identity property.");
                }
                _ = ReadBadDebtBalance(encounter, path);
                engine?.ValidateOverrides(engine.ResolveEntityType(nameof(Encounter)), MappedProperties(encounter));
            }
        }

        for (var i = 0; i < spec.Entities.Count; i++)
        {
            var path = $"entities[{i}]";
            var entity = spec.Entities[i] ?? throw Error(path, "Expected an entity object.");
            if (string.IsNullOrWhiteSpace(entity.Type))
            {
                throw Error($"{path}.type", "A mapped entity type is required.");
            }

            var entityLinks = ReadLinks(entity, path).ToArray();
            foreach (var (_, reference) in entityLinks)
            {
                if (!links.Contains(reference))
                {
                    throw Error($"{path}.linkTo", $"Unknown link '{reference}'. Use an encounter key or an earlier entity key.");
                }
            }

            if (entity.Key is not null)
            {
                ValidateKey(entity.Key, $"{path}.key");
                if (reserved.Contains(entity.Key) || !links.Add(entity.Key))
                {
                    throw Error($"{path}.key", $"The key '{entity.Key}' is already in use or reserved.");
                }
            }

            engine?.ValidateEntitySpec(entity.Type, entity.Values, entityLinks.Select(link => link.ForeignKey).OfType<string>());
        }

        return spec;
    }

    internal static string GetEncounterKey(EncounterSpec encounter, int index) =>
        encounter.Key ?? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static string Identity(string specKey, EncounterSpec encounter, int index) =>
        IdentityPrefix + specKey + (index == 0 && encounter.Key is null ? "" : IdentitySeparator + GetEncounterKey(encounter, index));

    internal static IEnumerable<(string? ForeignKey, string Reference)> ReadLinks(EntitySpec entity, string path)
    {
        if (entity.LinkTo.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            yield break;
        }
        if (entity.LinkTo.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entity.LinkTo.GetString()))
        {
            yield return (null, entity.LinkTo.GetString()!);
            yield break;
        }
        if (entity.LinkTo.ValueKind != JsonValueKind.Object)
        {
            throw Error($"{path}.linkTo", "Use a reference key or an object mapping foreign key names to reference keys.");
        }
        foreach (var member in entity.LinkTo.EnumerateObject())
        {
            if (member.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(member.Value.GetString()))
            {
                throw Error($"{path}.linkTo.{member.Name}", "A nonempty reference key is required.");
            }
            yield return (member.Name, member.Value.GetString()!);
        }
    }

    internal static TEnum? ParseEnum<TEnum>(string? value) where TEnum : struct, Enum =>
        value is null ? null : Enum.Parse<TEnum>(value.Replace(' ', '_'), ignoreCase: true);

    internal static SeedValidationException Error(string property, string message, string? hint = null) =>
        new("validate_spec", nameof(SeedSpec), property, message, hint, "invalid_spec");

    private static void ValidateKey(string? key, string path)
    {
        if (string.IsNullOrEmpty(key) || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
        {
            throw Error(path, "Use a nonempty key containing only ASCII letters, digits, hyphens and underscores.");
        }
    }

    private static void ValidateProvider(ProviderSpec? provider, string path, ModelGraphEngine? engine)
    {
        ValidateEnum<UsStateCode>(provider?.State, $"{path}.state");
        ValidateProperties(provider?.Properties, nameof(Provider), path, engine);
    }

    // Provider and payor properties are checked against the EF model like encounter properties.
    private static void ValidateProperties(Dictionary<string, JsonElement>? properties, string entity, string path, ModelGraphEngine? engine)
    {
        if (properties is null)
        {
            return;
        }
        foreach (var property in properties.Keys.Where(key => key.Equals("Id", StringComparison.OrdinalIgnoreCase)))
        {
            throw Error($"{path}.properties.{property}", "The Seeder owns this identity property.");
        }
        engine?.ValidateOverrides(engine.ResolveEntityType(entity), properties);
    }

    // The charge attribute stores quantity at two decimal places.
    internal static decimal ChargeQuantity(ChargeSpec charge) =>
        decimal.Round(charge.Quantity ?? 1, 2, MidpointRounding.AwayFromZero);

    internal static string PayorTypeName(string alias) => _payorTypes[alias];

    private static void ValidatePayor(PayorSpec? payor, string path, ModelGraphEngine? engine)
    {
        ValidateEnum<UsStateCode>(payor?.State, $"{path}.state");
        ValidateProperties(payor?.Properties, nameof(Payor), path, engine);
        if (payor?.Name is { } name && string.IsNullOrWhiteSpace(name))
        {
            throw Error($"{path}.name", "Use a nonempty payor name.");
        }
        if (payor?.Alias is { } alias && !_payorTypes.ContainsKey(alias))
        {
            throw Error($"{path}.alias", $"Unknown alias '{alias}'.", $"Valid aliases: {string.Join(", ", _payorTypes.Keys)}.");
        }
    }

    internal static Dictionary<string, JsonElement>? MappedProperties(EncounterSpec encounter) =>
        encounter.Properties?.Where(pair => !IsBadDebtBalanceProperty(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);

    internal static string? ReadBadDebtBalance(EncounterSpec encounter, string path = "encounter")
    {
        var overrides = encounter.Properties?.Where(pair => IsBadDebtBalanceProperty(pair.Key)).ToArray() ?? [];
        if (overrides.Length == 0)
        {
            return null;
        }

        var value = overrides[0].Value;
        if (overrides.Length > 1 || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var amount))
        {
            throw Error($"{path}.properties.{BadDebtBalanceProperty}", "Supply one numeric bad-debt balance in dollars.");
        }

        return amount.ToString(CultureInfo.InvariantCulture);
    }

    private static bool IsBadDebtBalanceProperty(string name) => name.Equals(BadDebtBalanceProperty, StringComparison.OrdinalIgnoreCase);

    private static void ValidatePatient(PatientSpec? patient, string path)
    {
        ValidateEnum<UsStateCode>(patient?.State, $"{path}.state");
        ValidateEnum<Gender>(patient?.Gender, $"{path}.gender");
        if (patient?.Age is < 0 or > 130)
        {
            throw Error($"{path}.age", "Age must be between 0 and 130.");
        }
    }

    private static void ValidateEnum<TEnum>(string? value, string path) where TEnum : struct, Enum
    {
        if (value is not null && !Enum.GetNames<TEnum>().Contains(value.Replace(' ', '_'), StringComparer.OrdinalIgnoreCase))
        {
            throw Error(path, $"Unknown {typeof(TEnum).Name} '{value}'.", $"Valid values: {string.Join(", ", Enum.GetNames<TEnum>())}.");
        }
    }

    internal static object Schema() => new
    {
        key = "Required. ASCII letters, digits, hyphens and underscores. LegacyAccountId starts with SEED-SPEC-{key} and fits 32 characters.",
        description = "Optional. Shown by list for built-in scenarios.",
        provider = new[] { "string name shorthand OR object: name", "state", "npi", "ein", "alias", "properties (mapped Provider columns, e.g. isAcceptingMileageOnlyCharges)" },
        payor = new[] { "string name shorthand OR object: name", "alias", "state", "properties (mapped Payor columns, e.g. isFractionalMileageAccepted)" },
        patient = new[] { "firstName", "lastName", "dateOfBirth", "age", "gender", "state", "ssn" },
        discovery = "Use 'e2 seed-schema --search <text> --json' to find EF entity and Postgres table names, and 'e2 seed-schema --entity <Name> --json' for columns, enums, and foreign keys.",
        encounters = new
        {
            fields = new[] { "key", "levelOfService", "status", "responseType", "track", "step", "dateOfService", "encounterNumber", "mileage", "chiefComplaint", "provider", "payor", "payors (ordered: primary first)", "patient" },
            notes = new[] { "body (required)", "category", "isPinned" },
            diagnoses = "Array of ICD-10 codes or diagnosis descriptions.",
            charges = new[] { "key", "hcpcs (required)", "quantity", "unitPrice (dollars)", "status (Pending|Posted)" },
            credits = new[] { "amount (required, dollars)", "type (CreditAdjustmentType, default Payment)", "description", "status (Pending|Posted)", "chargeKey", "payor", "denialCodes" },
            tags = "Array of tag names.",
            properties = "Object of mapped Encounter scalar properties. BadDebtBalance stores optional fixture metadata in dollars for backends that support the encounter tag."
        },
        entities = new
        {
            fields = new[] { "type (required)", "key", "linkTo", "values" },
            type = "EF CLR type or table name.",
            key = "Optional reference name for later entries.",
            linkTo = "A reference key or { foreignKeyProperty: referenceKey }. Use provider, payor, patient, encounter (one encounter), an encounter key (1-based position by default), <encounterKey>.provider|payor|patient, or the key of an earlier entity.",
            values = "Object of mapped scalar properties. Missing required values and relationships are filled from the EF model."
        },
        values = new
        {
            status = Enum.GetNames<EncounterStatus>(),
            state = Enum.GetNames<UsStateCode>(),
            gender = Enum.GetNames<Gender>(),
            levelOfService = new[] { "BLS", "ALS", "ALS2", "SCT" },
            responseType = new[] { "Emergency", "Non-Emergency" },
            track = new[] { "Standard Track", "Review Pt Billing Track" },
            step = BaselineLookups.StandardSteps,
            creditType = Enum.GetNames<CreditAdjustmentType>(),
            levelOfServiceLookup = "Other levels of service can be selected by their loaded reference name.",
            payorAlias = _payorTypes.Keys
        },
        example = new
        {
            key = "smoke",
            provider = new { name = "Fixture EMS", state = "FL" },
            payor = new { name = "Fixture Insurance", alias = "Commercial", state = "FL" },
            encounters = new[] { new { key = "approved", status = "Approved" } },
            entities = new[] { new { type = "EncounterTag", linkTo = "approved", values = new { key = "smoke", value = "true" } } }
        }
    };
}
