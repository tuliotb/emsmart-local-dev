using System.Text.Json;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;

public static class SeedScenarioParameterValidator
{
    public static bool TryValidate(
        SeedScenarioDescriptor descriptor,
        IReadOnlyDictionary<string, object?> raw,
        out IReadOnlyDictionary<string, object?> normalized,
        out string? error)
    {
        var result = new Dictionary<string, object?>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in raw)
        {
            if (!seen.Add(pair.Key))
            {
                normalized = result;
                error = $"Duplicate parameter '{pair.Key}'.";
                return false;
            }

            var definition = descriptor.Parameters.FirstOrDefault(
                parameter => parameter.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));

            if (definition is null)
            {
                normalized = result;
                error = $"Scenario '{descriptor.Name}' does not support parameter '{pair.Key}'.";
                return false;
            }

            if (pair.Value is null)
            {
                normalized = result;
                error = $"Parameter '{definition.Name}' cannot be null.";
                return false;
            }

            if (!TryConvert(pair.Value, definition.Type, out var value))
            {
                normalized = result;
                error = $"Parameter '{definition.Name}' must be a valid {definition.Type}.";
                return false;
            }

            if (definition.Name.EndsWith("Count", StringComparison.OrdinalIgnoreCase) && (int)value! < 1)
            {
                normalized = result;
                error = $"Parameter '{definition.Name}' must be at least 1.";
                return false;
            }

            if (definition.Name is "mixStrategy")
            {
                var choices = new[] { "Realistic", "AllRoutine", "AllEmergency", "Diverse", "CardiacFocus", "TraumaFocus" };
                value = choices.FirstOrDefault(choice => choice.Equals((string)value!, StringComparison.OrdinalIgnoreCase));

                if (value is null)
                {
                    normalized = result;
                    error = "Invalid mixStrategy.";
                    return false;
                }
            }

            if (definition.Name is "levelOfService")
            {
                var choices = new[] { "BLS", "ALS" };
                value = choices.FirstOrDefault(choice => choice.Equals((string)value!, StringComparison.OrdinalIgnoreCase));

                if (value is null)
                {
                    normalized = result;
                    error = "Invalid levelOfService.";
                    return false;
                }
            }

            result[definition.Name] = value;
        }

        foreach (var definition in descriptor.Parameters)
        {
            if (definition.Required && !result.ContainsKey(definition.Name))
            {
                normalized = result;
                error = $"Parameter '{definition.Name}' is required.";
                return false;
            }
        }

        var total = descriptor.Parameters
            .Where(parameter => parameter.Name.EndsWith("Count", StringComparison.OrdinalIgnoreCase))
            .Sum(parameter => (long)(result.TryGetValue(parameter.Name, out var value)
                ? (int)value!
                : parameter.DefaultValue is int defaultValue ? defaultValue : 0));

        if (descriptor.Name.Equals("post-track-change-rule", StringComparison.OrdinalIgnoreCase))
        {
            total *= 3;
        }

        if (total > 1000)
        {
            normalized = result;
            error = "Combined encounter count cannot exceed 1000.";
            return false;
        }

        normalized = result;
        error = null;
        return true;
    }

    private static bool TryConvert(object raw, string type, out object? value)
    {
        if (raw is JsonElement json)
        {
            if (type == "int" && json.ValueKind == JsonValueKind.Number && json.TryGetInt32(out var jsonInteger))
            {
                value = jsonInteger;
                return true;
            }

            if (type == "bool" && json.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = json.GetBoolean();
                return true;
            }

            if (type == "string" && json.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(json.GetString()))
            {
                value = json.GetString();
                return true;
            }

            value = null;
            return false;
        }

        value = null;

        if (type == "int")
        {
            if (raw is int integer)
            {
                value = integer;
                return true;
            }

            if (raw is string text && int.TryParse(
                text,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        if (type == "bool")
        {
            if (raw is bool boolean)
            {
                value = boolean;
                return true;
            }

            if (raw is string text && bool.TryParse(text, out var parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        if (type == "string" && raw is string textValue && !string.IsNullOrWhiteSpace(textValue))
        {
            value = textValue;
            return true;
        }

        return false;
    }
}