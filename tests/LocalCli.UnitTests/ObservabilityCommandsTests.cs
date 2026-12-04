using System.Text.Json;
using EMSmart.LocalCli;

namespace LocalCli.UnitTests;

public class ObservabilityCommandsTests
{
    [Theory]
    [InlineData("30s", 30)]
    [InlineData("5m", 300)]
    [InlineData("2h", 7200)]
    [InlineData("1d", 86400)]
    public void ParsesDurations(string value, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), ObservabilityCommands.ParseDuration(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("5minutes")]
    [InlineData("5m30s")]
    [InlineData("0m")]
    [InlineData("-5m")]
    [InlineData("2147483647d")]
    public void RejectsInvalidDurations(string value)
    {
        Assert.Contains("--since", Assert.Throws<CliException>(() => ObservabilityCommands.ParseDuration(value)).Message);
    }

    [Fact]
    public void BuildsLogQlWithQuotedLabelsAndFilters()
    {
        Assert.Equal("""{service_name="api"}""", ObservabilityCommands.BuildLogQuery("api", null, null));
        Assert.Equal("""{service_name=~".+"}""", ObservabilityCommands.BuildLogQuery("all", null, null));
        Assert.Equal("""{service_name="a\\b\"c"} |= "line\nC:\\logs \"case\"" |~ "(?i)\\b(ERR|Error|FTL|Fatal|Critical)\\b" """.TrimEnd(),
            ObservabilityCommands.BuildLogQuery("a\\b\"c", "line\nC:\\logs \"case\"", "ERROR"));
        Assert.Equal("""{service_name="all-svc", db="am21776-local"} |= "abc123" |= "import" != "Pooling" """,
            ObservabilityCommands.BuildLogQuery("all-svc", "import", null, db: "am21776-local", traceId: "abc123", exclude: "Pooling") + " ");
        Assert.Throws<CliException>(() => ObservabilityCommands.BuildLogQuery("api", null, "nonexistent"));
    }

    [Fact]
    public void UnwrapsSerilogJsonDeduplicatesAndReportsTruncation()
    {
        var serilogLine = """{"Message":"Processing message \"Import\"","SourceContext":"EMSmartApi.Worker","TraceId":"0c6e4db0","Exception":{"Type":"NullReferenceException","Message":"boom","StackTrace":"   at Demo.Run()"},"level":"error"}""";
        var serilogDuplicateWithUnderscoreLevel = """{"Message":"Processing message \"Import\"","SourceContext":"EMSmartApi.Worker","TraceId":"0c6e4db0","Exception":{"Type":"NullReferenceException","Message":"boom","StackTrace":"   at Demo.Run()"},"_level":"error","level":"error"}""";
        var payload = JsonSerializer.SerializeToElement(new
        {
            status = "success",
            data = new
            {
                result = new[]
                {
                    new
                    {
                        stream = new { service_name = "api" },
                        values = new[]
                        {
                            new[] { "1700000003000000000", serilogLine },
                            new[] { "1700000003000000000", serilogDuplicateWithUnderscoreLevel },
                            new[] { "1700000002000000000", """{"Message":"second","level":"info"}""" },
                            new[] { "1700000001000000000", """{"Message":"oldest","level":"info"}""" }
                        }
                    }
                }
            }
        });

        var result = ObservabilityCommands.ReadLogsWithMetadata(payload, limit: 2);
        Assert.True(result.Truncated);
        Assert.Equal(1, result.DuplicatesRemoved);
        Assert.Equal(2, result.Entries.Length);
        Assert.Equal("second", result.Entries[0].Message);
        Assert.Equal("info", result.Entries[0].Level);
        Assert.Equal("""Processing message "Import" """.TrimEnd(), result.Entries[1].Message);
        Assert.Equal("error", result.Entries[1].Level);
        Assert.Equal("EMSmartApi.Worker", result.Entries[1].Source);
        Assert.Equal("0c6e4db0", result.Entries[1].TraceId);
        Assert.Equal($"NullReferenceException: boom{Environment.NewLine}   at Demo.Run()", result.Entries[1].Exception);

        var rawResult = ObservabilityCommands.ReadLogsWithMetadata(payload, limit: 2, raw: true);
        Assert.Equal(serilogLine, rawResult.Entries[1].Message);
        Assert.Null(rawResult.Entries[1].Level);
    }

    [Fact]
    public void FlattensStreamsWithChronologicalTimestampsAndMultilineMessages()
    {
        using var payload = JsonDocument.Parse("""
            {"status":"success","data":{"result":[
              {"stream":{"service_name":"api"},"values":[
                ["1700000001000000009","Exception\n   at Example.Method()"],["1700000000000000001","oldest"]]},
              {"stream":{"service_name":"worker"},"values":[
                ["bad","ignored"],["1700000001000000002","worker started"]]}
            ]}}
            """);
        var entries = ObservabilityCommands.ReadLogs(payload.RootElement, 2);
        Assert.Equal(new[]
        {
            new ObservabilityCommands.LogEntry("2023-11-14T22:13:21.000000002Z", "worker", "worker started"),
            new ObservabilityCommands.LogEntry("2023-11-14T22:13:21.000000009Z", "api", "Exception\n   at Example.Method()")
        }, entries);
    }

    [Fact]
    public void TruncatesLongLogsAtAUnicodeCharacterBoundary()
    {
        var message = new string('a', 8191) + "🌎" + new string('b', 100);
        var payload = JsonSerializer.SerializeToElement(new
        {
            data = new { result = new[] { new { stream = new { service_name = "api" }, values = new[] { new[] { "1", message } } } } }
        });
        var entry = Assert.Single(ObservabilityCommands.ReadLogs(payload, 50));
        Assert.Equal(new string('a', 8191) + "…", entry.Message);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("WeBApi")]
    public void FiltersTempoSearchByServiceSubstringAndDuration(string service)
    {
        using var payload = JsonDocument.Parse("""
            {"traces":[
              {"traceID":"ab","rootServiceName":"EMSmartApi.WebApi:Development",
               "rootTraceName":"GET /encounters","startTimeUnixNano":"300","durationMs":79,"spanSet":{"matched":5}},
              {"traceID":"ac","serviceName":"EMSmartApi.WebApi","startTimeUnixNano":"200","durationMs":90,"spanCount":6},
              {"traceID":"ad","rootServiceName":"EMSmartApi.WebApi","startTimeUnixNano":"400","durationMs":10},
              {"traceID":"ae","rootServiceName":"WorkerApp","startTimeUnixNano":"500","durationMs":100}
            ]}
            """);
        var traces = ObservabilityCommands.ReadTraceSearch(payload.RootElement, service, 50, 10);
        Assert.Collection(traces,
            trace => Assert.Equal(new ObservabilityCommands.TraceSummary("ab", "EMSmartApi.WebApi:Development",
                "GET /encounters", "300", 79, 5), trace),
            trace =>
            {
                Assert.Equal("ac", trace.TraceId);
                Assert.Equal(6, trace.SpanCount);
            });
        Assert.Equal("ab", Assert.Single(ObservabilityCommands.ReadTraceSearch(payload.RootElement, service, 50, 1)).TraceId);
    }

    [Theory]
    [InlineData("batches", false)]
    [InlineData("resourceSpans", true)]
    public void ReadsSpansAcrossBatchesWithHttpDbAndExceptionAttributes(string resourceSpans, bool wrapped)
    {
        var payload = """
            {"RESOURCES":[
              {"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"worker"}}]},
               "scopeSpans":[{"spans":[{
                 "spanId":"db","parentSpanId":"request","name":"SELECT","kind":"SPAN_KIND_CLIENT",
                 "startTimeUnixNano":"2500000","endTimeUnixNano":"5000000","status":{"code":"STATUS_CODE_ERROR"},
                 "attributes":[{"key":"db.statement","value":{"stringValue":"SELECT 1"}},
                               {"key":"otel.status_code","value":{"stringValue":"ERROR"}}],
                 "events":[{"name":"exception","attributes":[{"key":"exception.message","value":{"stringValue":"connection failed"}}]}]
               }]}]},
              {"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"EMSmartApi.WebApi"}}]},
               "scopeSpans":[{"spans":[{
                 "spanId":"request","name":"GET /encounters/{id}","kind":"SPAN_KIND_SERVER",
                 "startTimeUnixNano":"1000000","endTimeUnixNano":"11000000","status":{"code":2},
                 "attributes":[{"key":"http.method","value":{"stringValue":"GET"}},
                               {"key":"http.route","value":{"stringValue":"/encounters/{id}"}},
                               {"key":"http.status_code","value":{"intValue":"500"}}]
               }]}]}
            ]}
            """.Replace("RESOURCES", resourceSpans);
        using var document = JsonDocument.Parse(wrapped ? "{\"trace\":" + payload + "}" : payload);
        var spans = ObservabilityCommands.ReadTraceSpans(document.RootElement);
        Assert.Collection(spans,
            request =>
            {
                Assert.Equal("request", request.SpanId);
                Assert.Empty(request.ParentSpanId);
                Assert.Equal("EMSmartApi.WebApi", request.Service);
                Assert.Equal("SPAN_KIND_SERVER", request.Kind);
                Assert.Equal(10, request.DurationMs);
                Assert.Equal("STATUS_CODE_ERROR", request.StatusCode);
                Assert.Equal("GET", request.Attributes["http.method"]);
                Assert.Equal("/encounters/{id}", request.Attributes["http.route"]);
                Assert.Equal(500L, request.Attributes["http.status_code"]);
            },
            database =>
            {
                Assert.Equal("request", database.ParentSpanId);
                Assert.Equal("worker", database.Service);
                Assert.Equal(2.5, database.DurationMs);
                Assert.Equal("STATUS_CODE_ERROR", database.StatusCode);
                Assert.Equal("SELECT 1", database.Attributes["db.statement"]);
                Assert.Equal("ERROR", database.Attributes["otel.status_code"]);
                Assert.Equal("connection failed", database.Attributes["exception.message"]);
            });
    }

    [Fact]
    public void AuditEncodesAllFilters()
    {
        var options = CliOptions.Parse(["audit", "--entity", "Encounter", "--id", "1/2", "--action", "Edit",
            "--field", "A+B", "--search", "new & old?", "--limit", "7", "--json"]);
        Assert.Equal("/api/events?entity=Encounter&entityId=1%2F2&action=Edit&field=A%2BB&search=new%20%26%20old%3F&limit=7",
            ObservabilityCommands.AuditPath(options));
        Assert.Equal("/api/events?limit=50", ObservabilityCommands.AuditPath(CliOptions.Parse(["audit"])));
        Assert.Equal("/api/status", ObservabilityCommands.AuditPath(CliOptions.Parse(["audit", "--status"])));
    }

    [Fact]
    public void BuildLogQuerySupportsIgnoreCaseGrep()
    {
        Assert.Equal("""{service_name="api"} |~ "(?i)app\\.config" """,
            ObservabilityCommands.BuildLogQuery("api", "app.config", null, ignoreCase: true) + " ");
    }

    [Fact]
    public void FormatTraceSpanIncludesHttpStatusSqlAndException()
    {
        var httpSpan = new ObservabilityCommands.TraceSpan("1", "", "EMSmartApi.WebApi", "PUT v1/providers", "SERVER", 15.2,
            "STATUS_CODE_UNSET", new Dictionary<string, object?> { ["http.response.status_code"] = 200L });
        Assert.Contains("PUT v1/providers STATUS_CODE_UNSET HTTP 200", ObservabilityCommands.FormatTraceSpan(httpSpan));

        var dbSpan = new ObservabilityCommands.TraceSpan("2", "1", "EMSmartApi.WebApi", "am21719-local", "CLIENT", 1.25,
            "STATUS_CODE_UNSET", new Dictionary<string, object?>
            {
                ["db.statement"] = "UPDATE provider\nSET is_allowing_unpriced_charges = @p0\nWHERE id = @p1"
            });
        Assert.Contains("SQL: UPDATE provider SET is_allowing_unpriced_charges = @p0 WHERE id = @p1",
            ObservabilityCommands.FormatTraceSpan(dbSpan));

        var errSpan = new ObservabilityCommands.TraceSpan("3", "1", "EMSmartApi.WebApi", "GET v1/providers/1", "SERVER", 3.1,
            "STATUS_CODE_ERROR", new Dictionary<string, object?>
            {
                ["http.status_code"] = 404L,
                ["exception.type"] = "NotFoundException",
                ["exception.message"] = "Provider 1 not found"
            });
        var formatted = ObservabilityCommands.FormatTraceSpan(errSpan);
        Assert.Contains("HTTP 404", formatted);
        Assert.Contains("ERR: NotFoundException: Provider 1 not found", formatted);
    }

    [Fact]
    public void FormatAuditEmptyHintSuggestsMatchingEntityAndListsAvailableValues()
    {
        using var facets = JsonDocument.Parse("""
            {
              "entity": [
                { "value": "Provider Profile", "count": 5 },
                { "value": "Encounter", "count": 2 }
              ],
              "field": [
                { "value": "Allow Unpriced Charges", "count": 5 }
              ],
              "action": [
                { "value": "Edit", "count": 5 }
              ]
            }
            """);
        var hint = ObservabilityCommands.FormatAuditEmptyHint("Provider", null, null, facets.RootElement);
        Assert.Contains("""Did you mean --entity "Provider Profile"?""", hint);
        Assert.Contains("Provider Profile (5), Encounter (2)", hint);

        var exactEmpty = ObservabilityCommands.FormatAuditEmptyHint("Provider Profile", null, null, facets.RootElement);
        Assert.Equal("No matching audit events.", exactEmpty);
    }

    [Fact]
    public void ReadTraceSearchFiltersByGrepSubstring()
    {
        using var payload = JsonDocument.Parse("""
            {
              "traces": [
                { "traceID": "aaa", "rootServiceName": "EMSmartApi.WebApi", "rootTraceName": "PUT v1/providers", "startTimeUnixNano": "200", "durationMs": 20 },
                { "traceID": "bbb", "rootServiceName": "EMSmartApi.WebApi", "rootTraceName": "POST", "startTimeUnixNano": "300", "durationMs": 2 },
                { "traceID": "ccc", "rootServiceName": "EMSmartApi.WebApi", "rootTraceName": "PUT v1/encounters", "startTimeUnixNano": "100", "durationMs": 40 }
              ]
            }
            """);
        var filtered = ObservabilityCommands.ReadTraceSearch(payload.RootElement, "WebApi", minMs: 0, limit: 10, grep: "PROVIDERS");
        var single = Assert.Single(filtered);
        Assert.Equal("aaa", single.TraceId);
    }
}
