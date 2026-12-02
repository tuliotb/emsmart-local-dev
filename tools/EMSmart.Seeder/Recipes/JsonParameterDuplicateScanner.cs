using System.Text.Json;

namespace EMSmart.Seeder.Recipes;

internal static class JsonParameterDuplicateScanner
{
    internal static bool TryValidate(string json, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "JSON root must be an object.";
                return false;
            }

            var hasParametersProperty = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals("parameters", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (hasParametersProperty)
                {
                    error = "Duplicate parameters property is not allowed.";
                    return false;
                }
                hasParametersProperty = true;
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var parameter in property.Value.EnumerateObject())
                {
                    if (!names.Add(parameter.Name))
                    {
                        error = "Duplicate parameter names are not allowed.";
                        return false;
                    }
                }
            }
        }
        catch (JsonException)
        {
            error = "Invalid JSON.";
            return false;
        }

        error = null;
        return true;
    }
}