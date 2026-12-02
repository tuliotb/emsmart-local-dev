using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace AuditInbox;

public sealed record AuditEvent(string Timestamp, string EntityName, string EntityId,
    string RecordIdentifier, string Source, string UserId, string Action, string FieldName,
    string Details, string? Before, string? After, string Json, string? DecodeError = null);

public static class AuditPayload
{
    public static IReadOnlyList<AuditEvent> Decode(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("CompressedPayload", out var compressed))
        {
            using var input = new MemoryStream(Convert.FromBase64String(compressed.GetString()!));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = gzip.Read(buffer)) != 0)
            {
                if (output.Length + read > 32 * 1024 * 1024)
                {
                    throw new InvalidDataException("Expanded audit batch exceeds 32 MiB.");
                }
                output.Write(buffer, 0, read);
            }
            using var expanded = JsonDocument.Parse(output.ToArray());
            return ReadBatch(expanded.RootElement);
        }
        if (root.TryGetProperty("AuditLogMessages", out var batch))
        {
            return ReadBatch(batch);
        }
        return [ReadEvent(root)];
    }

    private static IReadOnlyList<AuditEvent> ReadBatch(JsonElement batch)
    {
        var events = batch.EnumerateArray().Select(ReadEvent).ToArray();
        if (events.Length == 0)
        {
            throw new InvalidDataException("Audit batch contains no records.");
        }
        return events;
    }

    private static AuditEvent ReadEvent(JsonElement item)
    {
        string Text(string key) => item.TryGetProperty(key, out var value)
            && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
        var timestamp = Text("Timestamp");
        var entity = Text("EntityName");
        var action = Text("Action");
        if (entity.Length == 0 || action.Length == 0
            || !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date))
        {
            throw new InvalidDataException("Expected an audit record with Timestamp, EntityName and Action.");
        }
        var field = Text("FieldName");
        var details = Text("Details");
        var (before, after) = ExtractValues(action, field, details);
        return new AuditEvent(date.UtcDateTime.ToString("O"), entity, Text("EntityId"),
            Text("RecordIdentifier"), Text("Source"), Text("UserId"), action, field,
            details, before, after, item.GetRawText());
    }

    // DetailsFormatter writes prose rather than structured values. Only split an
    // unambiguous delimiter; the original Details remains the source of truth.
    public static (string? Before, string? After) ExtractValues(string action, string field, string details)
    {
        var marker = action == "Edit" ? $". Changed: {field} from "
            : action == "Add" ? $". Set: {field} to " : null;
        if (marker is null || field.Length == 0)
        {
            return (null, null);
        }
        var start = details.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0 || start != details.LastIndexOf(marker, StringComparison.Ordinal))
        {
            return (null, null);
        }
        var value = details[(start + marker.Length)..];
        if (action == "Add")
        {
            return (null, value);
        }
        var split = value.IndexOf(" to ", StringComparison.Ordinal);
        return split < 0 || split != value.LastIndexOf(" to ", StringComparison.Ordinal)
            ? (null, null) : (value[..split], value[(split + 4)..]);
    }
}
