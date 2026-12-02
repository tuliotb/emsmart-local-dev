using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.SQS.Model;
using Microsoft.Data.Sqlite;

namespace AuditInbox;

public sealed class AuditStore
{
    private readonly string connectionString;

    public AuditStore(InboxOptions options)
    {
        Directory.CreateDirectory(options.DataDirectory);
        var scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(options.QueueUrl))).ToLowerInvariant();
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(options.DataDirectory, scope + ".sqlite"),
            DefaultTimeout = 10
        }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY, sqs_id TEXT NOT NULL UNIQUE,
                received TEXT NOT NULL, body TEXT NOT NULL, attributes TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY, message_id INTEGER NOT NULL REFERENCES messages(id),
                timestamp TEXT NOT NULL, entity TEXT NOT NULL, entity_id TEXT NOT NULL,
                identifier TEXT NOT NULL, source TEXT NOT NULL, user_id TEXT NOT NULL,
                action TEXT NOT NULL, field TEXT NOT NULL, details TEXT NOT NULL,
                before_value TEXT, after_value TEXT, json TEXT NOT NULL, decode_error TEXT);
            CREATE INDEX IF NOT EXISTS events_entity ON events(entity, entity_id, id);
            CREATE INDEX IF NOT EXISTS events_timestamp ON events(timestamp);
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    public void Capture(Message message)
    {
        if (string.IsNullOrEmpty(message.MessageId))
        {
            throw new ArgumentException("An SQS message ID is required.");
        }
        var received = DateTime.UtcNow.ToString("O");
        IReadOnlyList<AuditEvent> events;
        try
        {
            events = AuditPayload.Decode(message.Body);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException
            or FormatException or InvalidOperationException or ArgumentException)
        {
            events = [new AuditEvent(received, "", "", "", "", "", "", "", "", null, null, "null", exception.Message)];
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO messages(sqs_id, received, body, attributes) VALUES($id, $received, $body, $attributes)
            ON CONFLICT(sqs_id) DO NOTHING RETURNING id;
            """;
        insert.Parameters.AddWithValue("$id", message.MessageId);
        insert.Parameters.AddWithValue("$received", received);
        insert.Parameters.AddWithValue("$body", message.Body);
        insert.Parameters.AddWithValue("$attributes", JsonSerializer.Serialize(new
        {
            message.Attributes,
            MessageAttributes = message.MessageAttributes.ToDictionary(pair => pair.Key, pair => new
            {
                pair.Value.DataType,
                pair.Value.StringValue,
                BinaryValue = pair.Value.BinaryValue is { } binary ? Convert.ToBase64String(binary.ToArray()) : null,
                pair.Value.StringListValues,
                BinaryListValues = pair.Value.BinaryListValues.Select(value => Convert.ToBase64String(value.ToArray())).ToArray()
            })
        }));
        var messageId = insert.ExecuteScalar();
        if (messageId is null)
        {
            transaction.Commit();
            return;
        }
        foreach (var item in events)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO events(message_id, timestamp, entity, entity_id, identifier, source, user_id,
                    action, field, details, before_value, after_value, json, decode_error)
                VALUES($message, $timestamp, $entity, $entityId, $identifier, $source, $user,
                    $action, $field, $details, $before, $after, $json, $error);
                """;
            foreach (var (key, value) in new (string, object?)[]
            {
                ("message", messageId), ("timestamp", item.Timestamp), ("entity", item.EntityName),
                ("entityId", item.EntityId), ("identifier", item.RecordIdentifier), ("source", item.Source),
                ("user", item.UserId), ("action", item.Action), ("field", item.FieldName),
                ("details", item.Details), ("before", item.Before), ("after", item.After),
                ("json", item.Json), ("error", item.DecodeError)
            })
            {
                command.Parameters.AddWithValue("$" + key, value ?? DBNull.Value);
            }
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // Sortable columns exposed to the viewer. Values are stored as sortable text
    // (timestamps are ISO-8601 UTC), so keyset pagination works on (column, id).
    private static readonly Dictionary<string, string> SortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["id"] = "id", ["time"] = "timestamp", ["entity"] = "entity", ["user"] = "source",
        ["action"] = "action", ["field"] = "field"
    };

    private static (List<string> Conditions, List<(string Name, object Value)> Parameters) Filter(
        IQueryCollection query, string? except = null)
    {
        var conditions = new List<string>();
        var parameters = new List<(string, object)>();
        foreach (var (parameter, column) in new[] { ("entity", "entity"), ("entityId", "entity_id"),
            ("action", "action"), ("field", "field") })
        {
            if (parameter != except && !string.IsNullOrWhiteSpace(query[parameter]))
            {
                conditions.Add($"{column} = ${parameter} COLLATE NOCASE");
                parameters.Add(("$" + parameter, query[parameter].ToString()));
            }
        }
        foreach (var (parameter, expression) in new[]
        {
            ("user", "source || ' ' || user_id"),
            ("search", "entity || ' ' || entity_id || ' ' || identifier || ' ' || source || ' ' || field || ' ' || details || ' ' || COALESCE(decode_error, '')")
        })
        {
            if (parameter != except && !string.IsNullOrWhiteSpace(query[parameter]))
            {
                conditions.Add($"instr(lower({expression}), lower(${parameter})) > 0");
                parameters.Add(("$" + parameter, query[parameter].ToString()));
            }
        }
        foreach (var parameter in new[] { "from", "to" })
        {
            if (!string.IsNullOrWhiteSpace(query[parameter]))
            {
                if (!DateTimeOffset.TryParse(query[parameter], CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var date))
                {
                    throw new ArgumentException($"Invalid {parameter} timestamp.");
                }
                conditions.Add($"timestamp {(parameter == "from" ? ">=" : "<=")} ${parameter}");
                parameters.Add(("$" + parameter, date.UtcDateTime.ToString("O")));
            }
        }
        if (query["errors"] == "true")
        {
            conditions.Add("decode_error IS NOT NULL");
        }
        return (conditions, parameters);
    }

    private static string Where(List<string> conditions) =>
        conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);

    private static void Bind(SqliteCommand command, List<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
    }

    public object Query(IQueryCollection query)
    {
        const int maxPageSize = 100;
        var pageSize = maxPageSize;
        if (query.ContainsKey("limit"))
        {
            if (!int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit < 1)
            {
                throw new ArgumentException("limit must be a positive integer.");
            }
            pageSize = Math.Min(limit, maxPageSize);
        }
        var sortKey = string.IsNullOrEmpty(query["sort"]) ? "id" : query["sort"].ToString();
        if (!SortColumns.TryGetValue(sortKey, out var sortColumn))
        {
            throw new ArgumentException($"Unsupported sort '{sortKey}'.");
        }
        var ascending = string.Equals(query["dir"], "asc", StringComparison.OrdinalIgnoreCase);
        var (conditions, parameters) = Filter(query);

        using var connection = Open();
        long total;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT count(*) FROM events" + Where(conditions);
            Bind(count, parameters);
            total = (long)count.ExecuteScalar()!;
        }

        using var command = connection.CreateCommand();
        Bind(command, parameters);
        var comparison = ascending ? ">" : "<";
        if (!string.IsNullOrEmpty(query["before"]))
        {
            // Cursor is "id" for the capture-order sort and "id:value" for other sorts.
            var cursorText = query["before"].ToString();
            var separator = cursorText.IndexOf(':');
            var idText = separator < 0 ? cursorText : cursorText[..separator];
            if (!long.TryParse(idText, out var before) || before <= 0 || (sortColumn != "id") != (separator >= 0))
            {
                throw new ArgumentException("Invalid pagination cursor.");
            }
            if (sortColumn == "id")
            {
                conditions.Add($"id {comparison} $before");
            }
            else
            {
                conditions.Add($"({sortColumn}, id) {comparison} ($beforeValue, $before)");
                command.Parameters.AddWithValue("$beforeValue", cursorText[(separator + 1)..]);
            }
            command.Parameters.AddWithValue("$before", before);
        }
        var direction = ascending ? "ASC" : "DESC";
        command.CommandText = "SELECT * FROM events" + Where(conditions)
            + (sortColumn == "id" ? $" ORDER BY id {direction}" : $" ORDER BY {sortColumn} {direction}, id {direction}")
            + " LIMIT $pageSize";
        command.Parameters.AddWithValue("$pageSize", pageSize + 1);
        using var reader = command.ExecuteReader();
        var rows = new List<object>();
        string? cursor = null;
        while (reader.Read())
        {
            if (rows.Count == pageSize)
            {
                return new { rows, total, nextCursor = cursor };
            }
            string Text(string column) => reader.GetString(reader.GetOrdinal(column));
            string? Optional(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : Text(column);
            var id = reader.GetInt64(reader.GetOrdinal("id"));
            cursor = sortColumn == "id" ? id.ToString(CultureInfo.InvariantCulture) : $"{id}:{Text(sortColumn)}";
            rows.Add(new
            {
                id, messageId = reader.GetInt64(reader.GetOrdinal("message_id")),
                timestamp = Text("timestamp"), entity = Text("entity"), entityId = Text("entity_id"),
                identifier = Text("identifier"), source = Text("source"), userId = Text("user_id"),
                action = Text("action"), field = Text("field"), details = Text("details"),
                before = Optional("before_value"), after = Optional("after_value"),
                json = Text("json"), decodeError = Optional("decode_error")
            });
        }
        return new { rows, total, nextCursor = (string?)null };
    }

    // Distinct values with counts for the filter pickers. Each facet ignores its own
    // filter so the picker still lists the alternatives to the current choice.
    public object Facets(IQueryCollection query)
    {
        using var connection = Open();
        var result = new Dictionary<string, object>();
        foreach (var (name, column) in new[] { ("entity", "entity"), ("action", "action"),
            ("field", "field"), ("user", "source") })
        {
            var (conditions, parameters) = Filter(query, except: name);
            conditions.Add($"{column} <> ''");
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {column}, count(*) FROM events{Where(conditions)} GROUP BY {column} COLLATE NOCASE ORDER BY count(*) DESC, {column} LIMIT 50";
            Bind(command, parameters);
            using var reader = command.ExecuteReader();
            var values = new List<object>();
            while (reader.Read())
            {
                values.Add(new { value = reader.GetString(0), count = reader.GetInt64(1) });
            }
            result[name] = values;
        }
        return result;
    }

    public object? GetMessage(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqs_id, received, body, attributes FROM messages WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new
        {
            sqsId = reader.GetString(0), received = reader.GetString(1),
            body = reader.GetString(2), attributes = reader.GetString(3)
        } : null;
    }
}
