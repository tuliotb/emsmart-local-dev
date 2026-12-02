using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;
using AuditInbox;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;
using Xunit;

public sealed class AuditCaptureTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "audit-inbox-tests-" + Guid.NewGuid());
    private InboxOptions Options => new("http://127.0.0.1:4566/000000000000/test-audit", directory);
    private const string Body = """
        {"Timestamp":"2026-09-22T12:00:00Z","EntityName":"Location","EntityId":123,
        "RecordIdentifier":"Test location","Source":"Local developer","UserId":7,"Action":"Edit",
        "FieldName":"Latitude","Details":"Updated Location. Changed: Latitude from 35.12 to null"}
        """;

    [Theory]
    [InlineData("single")]
    [InlineData("batch")]
    [InlineData("compressed")]
    public void DecodesPublishedFormatsAndNullChanges(string format)
    {
        var body = format switch
        {
            "batch" => "{\"AuditLogMessages\":[" + Body + "]}",
            "compressed" => Compressed("[" + Body + "]"),
            _ => Body
        };
        var row = Assert.Single(AuditPayload.Decode(body));
        Assert.Equal("35.12", row.Before);
        Assert.Equal("null", row.After);
        Assert.Equal("123", row.EntityId);
    }

    [Fact]
    public void DoesNotGuessAmbiguousValues()
    {
        Assert.Equal((null, null), AuditPayload.ExtractValues("Edit", "Name",
            "Updated Location. Changed: Name from A to B to C"));
    }

    [Fact]
    public void PersistsDeduplicatesAndIsolatesQueues()
    {
        var store = new AuditStore(Options);
        store.Capture(Message("one"));
        var restarted = new AuditStore(Options);
        restarted.Capture(Message("one"));
        var rows = Rows(restarted);
        Assert.Single(rows.EnumerateArray());
        Assert.Empty(Rows(new AuditStore(Options with { QueueUrl = Options.QueueUrl + "-other" })).EnumerateArray());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"unexpected\":true}")]
    [InlineData("{\"CompressedPayload\":\"invalid\"}")]
    public void RetainsUndecodableMessages(string body)
    {
        var store = new AuditStore(Options);
        store.Capture(new Message { MessageId = "broken", Body = body });
        var row = Assert.Single(Rows(store, ("errors", "true")).EnumerateArray());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("decodeError").ValueKind);
        var message = JsonSerializer.SerializeToElement(store.GetMessage(row.GetProperty("messageId").GetInt64()));
        Assert.Equal(body, message.GetProperty("body").GetString());
    }

    [Fact]
    public void RetainsBinaryTransportAttributesAsBase64()
    {
        var store = new AuditStore(Options);
        var message = Message("binary");
        message.MessageAttributes["attachment"] = new MessageAttributeValue
        {
            DataType = "Binary",
            BinaryValue = new MemoryStream([0, 1, 2, 255])
        };
        store.Capture(message);
        var row = Assert.Single(Rows(store).EnumerateArray());
        var saved = JsonSerializer.SerializeToElement(store.GetMessage(row.GetProperty("messageId").GetInt64()));
        using var attributes = JsonDocument.Parse(saved.GetProperty("attributes").GetString()!);
        Assert.Equal("AAEC/w==", attributes.RootElement.GetProperty("MessageAttributes")
            .GetProperty("attachment").GetProperty("BinaryValue").GetString());
    }

    [Fact]
    public void FiltersAndPaginatesWithoutRepeatingRowsWhenNewMessagesArrive()
    {
        var store = new AuditStore(Options);
        for (var i = 0; i < 105; i++)
        {
            store.Capture(Message(i.ToString()));
        }
        var first = Query(store, ("entity", "location"), ("entityId", "123"), ("field", "Latitude"),
            ("action", "Edit"), ("user", "developer"), ("search", "35.12"), ("from", "2026-09-22T11:59:00Z"));
        Assert.Equal(100, first.GetProperty("rows").GetArrayLength());
        store.Capture(Message("new-arrival"));
        var second = Rows(store, ("before", first.GetProperty("nextCursor").ToString()));
        Assert.Equal(5, second.GetArrayLength());
        Assert.Empty(Rows(store, ("entityId", "456")).EnumerateArray());
        Assert.Empty(Rows(store, ("to", "2026-09-21T00:00:00Z")).EnumerateArray());
        Assert.Throws<ArgumentException>(() => Query(store, ("from", "invalid")));
    }

    [Fact]
    public void HonorsExplicitPageSizeAndReturnsTheNextCursor()
    {
        var store = new AuditStore(Options);
        store.Capture(Message("one"));
        store.Capture(Message("two"));
        var first = Query(store, ("limit", "1"));
        Assert.Equal(2, first.GetProperty("total").GetInt64());
        Assert.Single(first.GetProperty("rows").EnumerateArray());
        var second = Query(store, ("limit", "1"), ("before", first.GetProperty("nextCursor").GetString()!));
        Assert.Single(second.GetProperty("rows").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        Assert.Throws<ArgumentException>(() => Query(store, ("limit", "0")));
    }

    [Fact]
    public void SortsAndPaginatesByColumnWithCountsAndFacets()
    {
        var store = new AuditStore(Options);
        for (var i = 0; i < 103; i++)
        {
            store.Capture(Message(i.ToString()));
        }
        var first = Query(store, ("sort", "action"), ("dir", "asc"));
        Assert.Equal(103, first.GetProperty("total").GetInt64());
        var ids = first.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(ids.Order(), ids);
        var second = Rows(store, ("sort", "action"), ("dir", "asc"), ("before", first.GetProperty("nextCursor").GetString()!));
        Assert.Equal(3, second.GetArrayLength());
        Assert.All(second.EnumerateArray(), row => Assert.True(row.GetProperty("id").GetInt64() > ids[^1]));
        Assert.Throws<ArgumentException>(() => Query(store, ("sort", "details")));
        Assert.Throws<ArgumentException>(() => Query(store, ("sort", "action"), ("before", "5")));

        var facets = JsonSerializer.SerializeToElement(store.Facets(new QueryCollection(
            new Dictionary<string, StringValues> { ["entity"] = "Location" })));
        var entity = Assert.Single(facets.GetProperty("entity").EnumerateArray());
        Assert.Equal(103, entity.GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task SavesBeforeDeletingAndDeduplicatesAfterDeleteFailure()
    {
        var store = new AuditStore(Options);
        var sqs = new Mock<IAmazonSQS>(MockBehavior.Strict);
        var attempts = 0;
        sqs.Setup(client => client.DeleteMessageAsync(Options.QueueUrl, "receipt", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Assert.Single(Rows(new AuditStore(Options)).EnumerateArray());
                return ++attempts == 1
                    ? Task.FromException<DeleteMessageResponse>(new IOException("delete failed"))
                    : Task.FromResult(new DeleteMessageResponse());
            });
        var consumer = new AuditConsumer(sqs.Object, Options, store, new ConsumerStatus(), NullLogger<AuditConsumer>.Instance);
        await Assert.ThrowsAsync<IOException>(() => consumer.CaptureAndDelete(Message("one"), default));
        await consumer.CaptureAndDelete(Message("one"), default);
        Assert.Single(Rows(store).EnumerateArray());
        sqs.VerifyAll();
    }

    [Fact]
    public async Task DoesNotDeleteWhenPersistenceFails()
    {
        var store = new AuditStore(Options);
        var file = Directory.GetFiles(directory, "*.sqlite").Single();
        using var connection = new SqliteConnection($"Data Source={file}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE events";
        command.ExecuteNonQuery();
        var sqs = new Mock<IAmazonSQS>(MockBehavior.Strict);
        var consumer = new AuditConsumer(sqs.Object, Options, store, new ConsumerStatus(), NullLogger<AuditConsumer>.Instance);
        await Assert.ThrowsAsync<SqliteException>(() => consumer.CaptureAndDelete(Message("one"), default));
        sqs.VerifyNoOtherCalls();
        command.CommandText = "SELECT count(*) FROM messages";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    private static Message Message(string id) => new() { MessageId = id, ReceiptHandle = "receipt", Body = Body };
    private static JsonElement Query(AuditStore store, params (string Key, string Value)[] filters) =>
        JsonSerializer.SerializeToElement(store.Query(new QueryCollection(filters.ToDictionary(
            item => item.Key, item => new StringValues(item.Value)))));
    private static JsonElement Rows(AuditStore store, params (string Key, string Value)[] filters) => Query(store, filters).GetProperty("rows");

    private static string Compressed(string value)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(value));
        }
        return JsonSerializer.Serialize(new { CompressedPayload = Convert.ToBase64String(output.ToArray()) });
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
