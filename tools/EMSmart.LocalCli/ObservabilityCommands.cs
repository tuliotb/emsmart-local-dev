using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace EMSmart.LocalCli;

internal static class ObservabilityCommands
{
    private const string LokiUrl = "http://127.0.0.1:3100/loki/api/v1/query_range";
    private const string TempoUrl = "http://127.0.0.1:3000/api/datasources/proxy/uid/tempo";
    private const string ContainerHint = "Run " + Doctor.StartContainersCommand + ".";
    private const string AuditHint = "Start the stack with e2 up --detach or e2 up.";
    private const long NanosecondsPerSecond = 1_000_000_000;

    internal sealed record LogEntry(string Timestamp, string Service, string Message,
        string? Level = null, string? Source = null, string? TraceId = null, string? Exception = null);
    internal sealed record LogReadResult(LogEntry[] Entries, bool Truncated, int DuplicatesRemoved);
    internal sealed record TraceSummary(string TraceId, string RootServiceName, string RootTraceName,
        string StartTimeUnixNano, long DurationMs, long? SpanCount);
    internal sealed record TraceSpan(string SpanId, string ParentSpanId, string Service, string Name, string Kind,
        double DurationMs, string StatusCode, Dictionary<string, object?> Attributes);

    internal static Task<int> RunAsync(CliOptions options, ConsoleOutput output, CancellationToken cancellationToken) =>
        options.Command switch
        {
            "logs" => LogsAsync(options, output, cancellationToken),
            "traces" => TracesAsync(options, output, cancellationToken),
            "audit" => AuditAsync(options, output, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported evidence command '{options.Command}'.")
        };

    internal static TimeSpan ParseDuration(string duration)
    {
        var secondsPerUnit = duration.LastOrDefault() switch
        {
            's' => 1, 'm' => 60, 'h' => 3600, 'd' => 86400, _ => 0
        };
        if (secondsPerUnit == 0 ||
            !int.TryParse(duration.AsSpan(0, duration.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ||
            amount <= 0 || (long)amount * secondsPerUnit > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
        {
            throw new CliException("--since must be a positive duration such as 30s, 5m, 2h, or 1d.");
        }
        return TimeSpan.FromTicks((long)amount * secondsPerUnit * TimeSpan.TicksPerSecond);
    }

    internal static string BuildLogQuery(string service, string? grep, string? level,
        string? db = null, string? traceId = null, string? exclude = null, bool ignoreCase = false)
    {
        var labels = new List<string>
        {
            service.Equals("all", StringComparison.OrdinalIgnoreCase)
                ? """service_name=~".+" """.TrimEnd()
                : "service_name=" + QuoteLogQl(service)
        };
        if (!string.IsNullOrWhiteSpace(db))
        {
            labels.Add("db=" + QuoteLogQl(db));
        }
        var query = "{" + string.Join(", ", labels) + "}";
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            query += " |= " + QuoteLogQl(traceId);
        }
        if (grep is not null)
        {
            query += ignoreCase
                ? " |~ " + QuoteLogQl("(?i)" + Regex.Escape(grep))
                : " |= " + QuoteLogQl(grep);
        }
        if (exclude is not null)
        {
            query += " != " + QuoteLogQl(exclude);
        }
        if (level is not null)
        {
            var levels = level.ToLowerInvariant() switch
            {
                "trace" or "verbose" or "vrb" => "TRC|Trace|VRB|Verbose",
                "debug" or "dbg" => "DBG|Debug",
                "info" or "information" or "inf" => "INF|Info|Information",
                "warn" or "warning" or "wrn" => "WRN|Warn|Warning",
                "error" or "err" => "ERR|Error|FTL|Fatal|Critical",
                "fatal" or "ftl" or "critical" => "FTL|Fatal|Critical",
                _ => throw new CliException("--level accepts trace, debug, info, warning, error, or fatal.")
            };
            query += " |~ " + QuoteLogQl($@"(?i)\b({levels})\b");
        }
        return query;
    }

    private static string QuoteLogQl(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

    internal static LogEntry[] ReadLogs(JsonElement payload, int limit, bool raw = false) =>
        ReadLogsWithMetadata(payload, limit, raw).Entries;

    internal static LogReadResult ReadLogsWithMetadata(JsonElement payload, int limit, bool raw = false)
    {
        if (Text(payload, "status") == "error")
        {
            throw new CliException($"Loki query failed: {Text(payload, "error")}");
        }
        var rawEntries = new List<(long Timestamp, string Service, string RawMessage)>();
        foreach (var stream in Items(payload, "data", "result"))
        {
            var service = Text(Property(stream, "stream"), "service_name");
            foreach (var value in Items(stream, "values"))
            {
                if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= 2 &&
                    long.TryParse(value[0].ToString(), CultureInfo.InvariantCulture, out var timestamp) && timestamp >= 0 &&
                    value[1].ValueKind == JsonValueKind.String)
                {
                    rawEntries.Add((timestamp, service, value[1].GetString()!));
                }
            }
        }

        var seen = new HashSet<(long Timestamp, string Service, string Message, string? Source, string? Level, string? Exception)>();
        var unique = new List<LogEntry>(rawEntries.Count);
        var duplicatesRemoved = 0;
        foreach (var entry in rawEntries.OrderByDescending(entry => entry.Timestamp))
        {
            var timestamp = FormatTimestamp(entry.Timestamp);
            var parsed = ParseLogEntry(timestamp, entry.Service, entry.RawMessage, raw: false);
            var key = (entry.Timestamp, entry.Service, parsed.Message, parsed.Source, parsed.Level, parsed.Exception);
            if (seen.Add(key))
            {
                unique.Add(raw ? new LogEntry(timestamp, entry.Service, Shorten(entry.RawMessage, 8192)) : parsed);
            }
            else
            {
                duplicatesRemoved++;
            }
        }

        var truncated = unique.Count > limit;
        var entries = unique.Take(limit).Reverse().ToArray();
        return new LogReadResult(entries, truncated, duplicatesRemoved);
    }

    private static LogEntry ParseLogEntry(string timestamp, string service, string rawMessage, bool raw)
    {
        if (!raw && rawMessage.Length > 2 && rawMessage[0] == '{')
        {
            try
            {
                using var doc = JsonDocument.Parse(rawMessage);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    var message = OptionalString(root, "Message") ?? OptionalString(root, "message") ?? OptionalString(root, "@mt");
                    if (message is not null)
                    {
                        var level = OptionalString(root, "level") ?? OptionalString(root, "Level") ?? OptionalString(root, "@l");
                        var source = OptionalString(root, "SourceContext") ?? OptionalString(root, "source");
                        var traceId = OptionalString(root, "TraceId") ?? OptionalString(root, "traceId") ?? OptionalString(root, "trace_id");
                        var exception = OptionalException(root, "Exception") ?? OptionalException(root, "@x") ?? OptionalException(root, "exception");
                        return new LogEntry(
                            timestamp,
                            service,
                            Shorten(message, 8192),
                            level,
                            source,
                            traceId,
                            exception is null ? null : Shorten(exception, 8192));
                    }
                }
            }
            catch (JsonException)
            {
                // Keep non-JSON or malformed messages verbatim.
            }
        }
        return new LogEntry(timestamp, service, Shorten(rawMessage, 8192));
    }

    private static string? OptionalString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static string? OptionalException(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop))
        {
            return null;
        }
        if (prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        if (prop.ValueKind == JsonValueKind.Object)
        {
            var type = OptionalString(prop, "Type");
            var message = OptionalString(prop, "Message");
            var stack = OptionalString(prop, "StackTrace");
            var header = (type, message) switch
            {
                ({ Length: > 0 }, { Length: > 0 }) => $"{type}: {message}",
                ({ Length: > 0 }, _) => type,
                (_, { Length: > 0 }) => message,
                _ => null
            };
            if (header is not null)
            {
                return string.IsNullOrWhiteSpace(stack) ? header : $"{header}{Environment.NewLine}{stack}";
            }
            return prop.GetRawText();
        }
        return null;
    }

    private static string FormatLogLine(LogEntry entry)
    {
        var level = string.IsNullOrWhiteSpace(entry.Level) ? "" : $" {entry.Level.ToUpperInvariant()}";
        var source = string.IsNullOrWhiteSpace(entry.Source) ? "" : $" {entry.Source.Split('.')[^1]}";
        var trace = string.IsNullOrWhiteSpace(entry.TraceId) ? "" : $" trace={entry.TraceId}";
        var line = $"{entry.Timestamp} [{entry.Service}]{level}{source}{trace} {entry.Message}";
        return string.IsNullOrWhiteSpace(entry.Exception) ? line : $"{line}{Environment.NewLine}{entry.Exception}";
    }

    private static string FormatTimestamp(long nanoseconds)
    {
        var seconds = DateTimeOffset.FromUnixTimeSeconds(nanoseconds / NanosecondsPerSecond);
        return FormattableString.Invariant($"{seconds:yyyy-MM-dd'T'HH:mm:ss}.{nanoseconds % NanosecondsPerSecond:D9}Z");
    }

    private static async Task<int> LogsAsync(CliOptions options, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var traceId = options.Value("--trace-id");
        if (traceId is not null && (traceId.Length is < 1 or > 32 || !traceId.All(char.IsAsciiHexDigit)))
        {
            throw new CliException("--trace-id must be a hexadecimal trace ID.");
        }
        var service = options.Value("--service") ?? (traceId is not null ? "all" : "api");
        if (string.IsNullOrWhiteSpace(service))
        {
            throw new CliException("--service requires a service name or all.");
        }

        var allSessions = options.Has("--all-sessions");
        var runningStack = allSessions ? null : LocalStack.TryReadRunningState(LocalStack.StateDirectory());
        var db = options.ExplicitDb ?? runningStack?.Db;
        var explicitSince = options.Value("--since");
        string since;
        DateTimeOffset start;
        DateTimeOffset end;
        if (explicitSince is not null)
        {
            since = explicitSince;
            (start, end) = TimeWindow(since);
        }
        else if (runningStack is not null)
        {
            since = "session";
            start = runningStack.StartedAt.AddSeconds(-2);
            end = DateTimeOffset.UtcNow;
        }
        else
        {
            since = "10m";
            (start, end) = TimeWindow(since);
        }

        var limit = options.IntegerOption("--limit", 100);
        // Fetch extra entries so duplicate sink lines and truncation detection stay accurate.
        var fetchLimit = Math.Min(Math.Max(limit * 2 + 1, limit + 1), 5000);
        var query = BuildLogQuery(service, options.Value("--grep"), options.Value("--level"), db, traceId,
            options.Value("--exclude"), options.Has("--ignore-case"));
        var url = WithQuery(LokiUrl, ("query", query), ("start", UnixNanoseconds(start)), ("end", UnixNanoseconds(end)),
            ("direction", "backward"), ("limit", Invariant(fetchLimit)));
        using var response = await GetJsonAsync(url, "Loki", ContainerHint, cancellationToken);
        var result = ReadLogsWithMetadata(response.RootElement, limit, options.Has("--raw"));
        var text = FormatLines(result.Entries.Select(FormatLogLine), "No matching logs.");
        if (result.Truncated)
        {
            text += $"{Environment.NewLine}[truncated: showing newest {limit} entries; pass --limit <n> or narrow with --grep/--exclude/--level/--trace-id]";
        }
        output.Result(new { ok = true, service, db, since, traceId, query, count = result.Entries.Length,
            truncated = result.Truncated, duplicatesRemoved = result.DuplicatesRemoved, entries = result.Entries }, text);
        return 0;
    }

    internal static TraceSummary[] ReadTraceSearch(JsonElement payload, string? service, int minMs, int limit, string? grep = null) =>
        Items(payload, "traces")
            .Where(trace => Text(trace, "traceID").Length > 0 && Number(trace, "durationMs") >= minMs &&
                (string.IsNullOrEmpty(service) || Text(trace, "rootServiceName").Contains(service, StringComparison.OrdinalIgnoreCase) ||
                    Text(trace, "serviceName").Contains(service, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(grep) || Text(trace, "rootTraceName").Contains(grep, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(trace => Number(trace, "startTimeUnixNano"))
            .Take(limit)
            .Select(trace => new TraceSummary(Text(trace, "traceID"), Text(trace, "rootServiceName"), Text(trace, "rootTraceName"),
                Text(trace, "startTimeUnixNano"), Number(trace, "durationMs"),
                OptionalNumber(trace, "spanCount") ?? OptionalNumber(Property(trace, "spanSet"), "matched")))
            .ToArray();

    internal static TraceSpan[] ReadTraceSpans(JsonElement payload)
    {
        if (Property(payload, "trace") is { ValueKind: JsonValueKind.Object } trace)
        {
            payload = trace;
        }
        var spans = new List<(long Start, TraceSpan Span)>();
        foreach (var batch in Items(payload, "batches").Concat(Items(payload, "resourceSpans")))
        {
            var resourceAttributes = ReadAttributes(Property(batch, "resource"));
            var service = resourceAttributes.GetValueOrDefault("service.name") as string ?? "";
            foreach (var scope in Items(batch, "scopeSpans").Concat(Items(batch, "instrumentationLibrarySpans")))
            {
                foreach (var span in Items(scope, "spans"))
                {
                    var start = Number(span, "startTimeUnixNano");
                    var durationMs = Math.Max(0, Number(span, "endTimeUnixNano") - start) / 1_000_000d;
                    var attributes = ReadAttributes(span);
                    foreach (var spanEvent in Items(span, "events"))
                    {
                        foreach (var (key, value) in ReadAttributes(spanEvent))
                        {
                            attributes.TryAdd(key, value);
                        }
                    }
                    var status = Text(Property(span, "status"), "code") switch
                    {
                        "" or "0" => "STATUS_CODE_UNSET",
                        "1" => "STATUS_CODE_OK",
                        "2" => "STATUS_CODE_ERROR",
                        var code => code
                    };
                    spans.Add((start, new TraceSpan(Text(span, "spanId"), Text(span, "parentSpanId"), service,
                        Text(span, "name"), Text(span, "kind"), durationMs, status, attributes)));
                }
            }
        }
        return spans.OrderBy(span => span.Start).Select(span => span.Span).ToArray();
    }

    private static Dictionary<string, object?> ReadAttributes(JsonElement owner, string property = "attributes")
    {
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var attribute in Items(owner, property))
        {
            attributes[Text(attribute, "key")] = AttributeValue(Property(attribute, "value"));
        }
        return attributes;
    }

    private static object? AttributeValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        foreach (var field in value.EnumerateObject())
        {
            return field.Name switch
            {
                "stringValue" => field.Value.GetString(),
                "intValue" when long.TryParse(field.Value.ToString(), CultureInfo.InvariantCulture, out var number) => number,
                "arrayValue" => Items(field.Value, "values").Select(AttributeValue).ToArray(),
                "kvlistValue" => ReadAttributes(field.Value, "values"),
                _ => field.Value.Clone()
            };
        }
        return null;
    }

    internal static string FormatTraceSpan(TraceSpan span)
    {
        var details = new List<string>();
        var httpStatus = span.Attributes.GetValueOrDefault("http.response.status_code")
            ?? span.Attributes.GetValueOrDefault("http.status_code");
        if (httpStatus is not null)
        {
            details.Add($"HTTP {httpStatus}");
        }
        var sql = span.Attributes.GetValueOrDefault("db.statement") as string
            ?? span.Attributes.GetValueOrDefault("db.query.text") as string;
        if (!string.IsNullOrWhiteSpace(sql))
        {
            var compactSql = Regex.Replace(sql.Trim(), @"\s+", " ");
            details.Add("SQL: " + Shorten(compactSql, 160));
        }
        var exceptionType = span.Attributes.GetValueOrDefault("exception.type") as string;
        var exceptionMessage = span.Attributes.GetValueOrDefault("exception.message") as string;
        if (!string.IsNullOrWhiteSpace(exceptionType) || !string.IsNullOrWhiteSpace(exceptionMessage))
        {
            var err = string.IsNullOrWhiteSpace(exceptionType) ? exceptionMessage!
                : string.IsNullOrWhiteSpace(exceptionMessage) ? exceptionType
                : $"{exceptionType}: {exceptionMessage}";
            details.Add("ERR: " + Shorten(Regex.Replace(err.Trim(), @"\s+", " "), 120));
        }
        var suffix = details.Count == 0 ? "" : " " + string.Join(" | ", details);
        return FormattableString.Invariant(
            $"{span.DurationMs,9:0.###} ms [{span.Service}] {span.Name} {span.StatusCode}{suffix}");
    }

    private static async Task<int> TracesAsync(CliOptions options, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var traceId = options.Value("--trace-id");
        if (traceId is not null)
        {
            if (traceId.Length is < 1 or > 32 || !traceId.All(char.IsAsciiHexDigit))
            {
                throw new CliException("--trace-id must be a hexadecimal Tempo trace ID.");
            }
            using var response = await GetJsonAsync($"{TempoUrl}/api/traces/{traceId}", "Grafana/Tempo", ContainerHint, cancellationToken);
            var spans = ReadTraceSpans(response.RootElement);
            output.Result(new { ok = true, traceId, spanCount = spans.Length, spans },
                FormatLines(spans.Select(FormatTraceSpan), "No spans found."));
            return 0;
        }

        var allSessions = options.Has("--all-sessions");
        var runningStack = allSessions ? null : LocalStack.TryReadRunningState(LocalStack.StateDirectory());
        var explicitSince = options.Value("--since");
        string since;
        DateTimeOffset start;
        DateTimeOffset end;
        if (explicitSince is not null)
        {
            since = explicitSince;
            (start, end) = TimeWindow(since);
        }
        else if (runningStack is not null)
        {
            since = "session";
            start = runningStack.StartedAt.AddSeconds(-2);
            end = DateTimeOffset.UtcNow;
        }
        else
        {
            since = "10m";
            (start, end) = TimeWindow(since);
        }

        var limit = options.IntegerOption("--limit", 50);
        var minMs = options.IntegerOption("--min-ms", 0, minimum: 0);
        var grep = options.Value("--grep");
        var service = options.Value("--service");
        var serverOnly = !options.Has("--all-spans");
        var fetchLimit = string.IsNullOrEmpty(grep) && string.IsNullOrEmpty(service)
            ? limit
            : Math.Min(Math.Max(limit * 4, 200), 1000);
        // Filter to server and consumer spans by default to include API requests and SQS workers
        // while avoiding 1-span outgoing HTTP client roots (e.g. Floci/Loki).
        var traceQuery = serverOnly ? "{ kind = server || kind = consumer }" : "{ true }";
        var url = WithQuery(TempoUrl + "/api/search", ("start", Invariant(start.ToUnixTimeSeconds())),
            ("end", Invariant(end.ToUnixTimeSeconds() + 1)), ("limit", Invariant(fetchLimit)),
            ("q", traceQuery), ("spss", "1"), ("minDuration", minMs == 0 ? null : Invariant(minMs) + "ms"));
        using var search = await GetJsonAsync(url, "Grafana/Tempo", ContainerHint, cancellationToken);
        var traces = ReadTraceSearch(search.RootElement, service, minMs, limit, grep);
        output.Result(new { ok = true, since, serverOnly, grep, count = traces.Length, traces },
            FormatLines(traces.Select(trace =>
                $"{trace.TraceId} {trace.DurationMs,7} ms [{trace.RootServiceName}] {trace.RootTraceName}"), "No matching traces."));
        return 0;
    }

    internal static string AuditPath(CliOptions options)
    {
        if (options.Has("--status"))
        {
            return "/api/status";
        }
        return WithQuery("/api/events", ("entity", options.Value("--entity")), ("entityId", options.Value("--id")),
            ("action", options.Value("--action")), ("field", options.Value("--field")), ("search", options.Value("--search")),
            ("limit", Invariant(options.IntegerOption("--limit", 50))));
    }

    private static async Task<int> AuditAsync(CliOptions options, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var url = $"http://127.0.0.1:{AppEnvironment.AuditInboxPort}" + AuditPath(options);
        using var response = await GetJsonAsync(url, "Audit Inbox", AuditHint, cancellationToken);
        var payload = response.RootElement;
        if (options.Has("--status"))
        {
            var consumer = Property(payload, "consumer");
            var error = Text(consumer, "error");
            output.Result(payload, $"Audit Inbox {Text(consumer, "state")} at {Text(payload, "queueUrl")}" +
                (error.Length == 0 ? "" : $"{Environment.NewLine}{error}"));
        }
        else
        {
            var rows = Items(payload, "rows").ToArray();
            if (rows.Length == 0 && (options.Value("--entity") is not null || options.Value("--field") is not null || options.Value("--action") is not null))
            {
                var hint = await BuildAuditEmptyHintAsync(options, cancellationToken);
                var hasSuggestion = hint.Contains(Environment.NewLine, StringComparison.Ordinal);
                output.Result(
                    hasSuggestion
                        ? new { rows = Array.Empty<object>(), total = 0, nextCursor = (string?)null, hint }
                        : (object)payload,
                    hint);
                return 0;
            }
            output.Result(payload, FormatLines(rows.Select(row =>
                $"{Text(row, "timestamp")} {Text(row, "entity")} #{Text(row, "entityId")} {Text(row, "action")} {Text(row, "field")} " +
                $"{Text(row, "before")} -> {Text(row, "after")}"), "No matching audit events."));
        }
        return 0;
    }

    internal static string FormatAuditEmptyHint(string? requestedEntity, string? requestedField, string? requestedAction, JsonElement facets)
    {
        var hints = new List<string>();
        AppendFacetHint("entity", "--entity", requestedEntity, facets, hints);
        AppendFacetHint("field", "--field", requestedField, facets, hints);
        AppendFacetHint("action", "--action", requestedAction, facets, hints);
        return hints.Count == 0
            ? "No matching audit events."
            : "No matching audit events." + Environment.NewLine + string.Join(Environment.NewLine, hints);

        static void AppendFacetHint(string facetKey, string flag, string? requested, JsonElement root, List<string> target)
        {
            if (string.IsNullOrWhiteSpace(requested))
            {
                return;
            }
            var values = Items(root, facetKey)
                .Select(item => (Value: Text(item, "value"), Count: Number(item, "count")))
                .Where(item => item.Value.Length > 0)
                .ToArray();
            if (values.Length == 0)
            {
                return;
            }
            var exact = values.Any(item => item.Value.Equals(requested, StringComparison.OrdinalIgnoreCase));
            if (exact)
            {
                return;
            }
            var close = values.Where(item => item.Value.Contains(requested, StringComparison.OrdinalIgnoreCase)).ToArray();
            var list = string.Join(", ", values.Take(10).Select(item => $"{item.Value} ({item.Count})"));
            var suggestion = close.Length > 0
                ? $" Did you mean {string.Join(" or ", close.Take(3).Select(item => $"{flag} \"{item.Value}\""))}?"
                : "";
            target.Add($"No exact {facetKey} match for \"{requested}\".{suggestion} Available {facetKey} values: {list}.");
        }
    }

    private static async Task<string> BuildAuditEmptyHintAsync(CliOptions options, CancellationToken cancellationToken)
    {
        try
        {
            using var facets = await GetJsonAsync($"http://127.0.0.1:{AppEnvironment.AuditInboxPort}/api/facets", "Audit Inbox", AuditHint, cancellationToken);
            return FormatAuditEmptyHint(options.Value("--entity"), options.Value("--field"), options.Value("--action"), facets.RootElement);
        }
        catch (CliException)
        {
            return "No matching audit events.";
        }
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, string service, string hint, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json");
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                var detail = Shorten(body.Trim(), 500);
                throw new CliException($"{service} returned HTTP {code}: {detail}{(code >= 500 ? " " + hint : "")}");
            }
            return JsonDocument.Parse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new CliException($"Could not reach {service} at {request.RequestUri!.GetLeftPart(UriPartial.Authority)}. {hint}");
        }
    }

    private static (DateTimeOffset Start, DateTimeOffset End) TimeWindow(string since)
    {
        var end = DateTimeOffset.UtcNow;
        var duration = ParseDuration(since);
        if (duration > end - DateTimeOffset.UnixEpoch)
        {
            throw new CliException("--since extends before the Unix epoch. Choose a shorter duration.");
        }
        return (end - duration, end);
    }

    private static string WithQuery(string path, params (string Name, string? Value)[] parameters) =>
        path + "?" + string.Join('&', parameters.Where(parameter => parameter.Value is not null)
            .Select(parameter => $"{parameter.Name}={Uri.EscapeDataString(parameter.Value!)}"));

    private static string UnixNanoseconds(DateTimeOffset time) => Invariant((time - DateTimeOffset.UnixEpoch).Ticks * 100);

    private static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatLines(IEnumerable<string> lines, string empty) =>
        string.Join(Environment.NewLine, lines.DefaultIfEmpty(empty));

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var result) ? result : default;

    private static IEnumerable<JsonElement> Items(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    private static IEnumerable<JsonElement> Items(JsonElement value, string parent, string name) => Items(Property(value, parent), name);

    private static string Text(JsonElement value, string name) => Property(value, name).ToString();

    private static long? OptionalNumber(JsonElement value, string name) =>
        long.TryParse(Text(value, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static long Number(JsonElement value, string name) => OptionalNumber(value, name) ?? 0;

    private static string Shorten(string value, int length) => value.Length <= length ? value :
        value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)] + "…";
}
