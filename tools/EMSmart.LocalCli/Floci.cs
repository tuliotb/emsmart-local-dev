using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EMSmart.LocalCli;

internal sealed class Floci(string backend, string toolingRoot, ConsoleOutput output)
{
    internal const string Url = "http://127.0.0.1:4566";
    private const string Account = "000000000000";
    private const string Bucket = "emsmart2-dev";
    private const string SqsContentType = "application/x-amz-json-1.0";

    internal static string QueuePrefix(string db) => $"local-{MigrationCache.ShortHash(db)}-";

    internal static Dictionary<string, string> QueueNames(string backend)
    {
        var queues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in new[] { "WebApi", "WorkerApp" })
        {
            var directory = Path.Combine(backend, "src", project);
            var baseline = ReadSettings(Path.Combine(directory, "appsettings.json"))["QueueManager"]?["queues"] as JsonArray ?? [];
            var overrides = ReadSettings(Path.Combine(directory, "appsettings.Development.json"))["QueueManager"]?["queues"] as JsonArray ?? [];
            for (var i = 0; i < Math.Max(baseline.Count, overrides.Count); i++)
            {
                var original = i < baseline.Count ? baseline[i] : null;
                var development = i < overrides.Count ? overrides[i] : null;
                var id = (string?)(development?["Id"] ?? original?["Id"]);
                var url = (string?)(development?["Configuration"]?["QueueUrl"] ?? original?["Configuration"]?["QueueUrl"]);
                var name = url?.Split('/')[^1];
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                {
                    queues.TryAdd(id, name);
                }
            }
        }
        return queues;
    }

    internal static string[] ScopedQueueNames(string db, IEnumerable<string> queues)
    {
        var prefix = QueuePrefix(db);
        return queues.Append("emsmart2-identity-verification-dev").Select(name => prefix + name)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static JsonObject ReadSettings(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static async Task<bool> ReachableAsync(CancellationToken cancellationToken = default)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, 4566, timeout.Token);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    internal static string ExternalImportFolder(string backend)
    {
        var webApi = Path.Combine(backend, "src", "WebApi");
        var development = ReadSettings(Path.Combine(webApi, "appsettings.Development.json"));
        var baseline = ReadSettings(Path.Combine(webApi, "appsettings.json"));
        var folder = (string?)(development["EncounterImportConfiguration"]?["s3FolderExternal"]
            ?? baseline["EncounterImportConfiguration"]?["s3FolderExternal"]);
        return string.IsNullOrWhiteSpace(folder) ? "encounter/external-import-requests" : folder.Trim('/');
    }

    internal static (string Xml, int RuleCount) BuildBucketNotificationXml(
        string db, IReadOnlyDictionary<string, string> queues, string externalImportFolder)
    {
        var prefix = QueuePrefix(db);
        var rules = new (string Id, string FolderPrefix, string QueueId)[]
        {
            ("external-encounter-import", externalImportFolder.Trim('/') + "/", "encounter-external-import-queue"),
            ("credit-batch-import", "import-credit-batches/input/", "credit-batch-posting-queue"),
            ("encounter-notes-import", "import-encounter-notes/input/", "encounter-notes-queue")
        };

        var sb = new StringBuilder();
        sb.Append("""<NotificationConfiguration xmlns="http://s3.amazonaws.com/doc/2006-03-01/">""");
        var count = 0;
        foreach (var (id, folderPrefix, queueId) in rules)
        {
            if (!queues.TryGetValue(queueId, out var queueName))
            {
                continue;
            }
            var queueArn = $"arn:aws:sqs:us-east-1:{Account}:{prefix}{queueName}";
            sb.Append("<QueueConfiguration>");
            sb.Append($"<Id>{SecurityElement.Escape(id)}</Id>");
            sb.Append($"<Queue>{SecurityElement.Escape(queueArn)}</Queue>");
            sb.Append("<Event>s3:ObjectCreated:*</Event>");
            sb.Append("<Filter><S3Key><FilterRule><Name>prefix</Name>");
            sb.Append($"<Value>{SecurityElement.Escape(folderPrefix)}</Value>");
            sb.Append("</FilterRule></S3Key></Filter>");
            sb.Append("</QueueConfiguration>");
            count++;
        }
        sb.Append("</NotificationConfiguration>");
        return (sb.ToString(), count);
    }

    public async Task<int> ConfigureBucketNotificationsAsync(string db, CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            return 0;
        }
        using var client = CreateClient();
        await EnsureBucketAsync(client, cancellationToken);
        var queues = QueueNames(backend);
        return await PutBucketNotificationsAsync(client, db, queues, cancellationToken);
    }

    // DynamoDB tables the worker needs (EmsmartCommon's MessageControlService and RunnerCheckpointService).
    // They hold message IDs only, so every scratch database shares them.
    internal static readonly string[] WorkerTables = ["MessageControlTable", "RunnerCheckpointTable"];

    internal static async Task EnsureWorkerTablesAsync(CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            return;
        }
        using var client = CreateClient();
        foreach (var table in WorkerTables)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url + "/")
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    TableName = table,
                    BillingMode = "PAY_PER_REQUEST",
                    AttributeDefinitions = new[] { new { AttributeName = "MessageId", AttributeType = "S" } },
                    KeySchema = new[] { new { AttributeName = "MessageId", KeyType = "HASH" } }
                }))
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-amz-json-1.0");
            request.Headers.Add("X-Amz-Target", "DynamoDB_20120810.CreateTable");
            Authorize(request, "dynamodb");
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!payload.Contains("ResourceInUseException", StringComparison.Ordinal))
                {
                    throw new CliException($"Floci CreateTable {table} failed: {payload[..Math.Min(300, payload.Length)]}");
                }
            }
        }
    }

    internal static async Task<string[]> DeleteScopedQueuesAsync(string db, CancellationToken cancellationToken)
    {
        return await DeleteQueuesByPrefixAsync(QueuePrefix(db), cancellationToken);
    }

    internal static async Task<string[]> ListLocalQueueUrlsAsync(CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            return [];
        }
        using var client = CreateClient();
        return await ListQueueUrlsAsync(client, "local-", cancellationToken);
    }

    internal static async Task<string[]> DeleteQueuesByPrefixAsync(string queueNamePrefix, CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            return [];
        }
        using var client = CreateClient();
        var urls = await ListQueueUrlsAsync(client, queueNamePrefix, cancellationToken);
        var deleted = new List<string>(urls.Length);
        foreach (var queueUrl in urls)
        {
            if (await DeleteQueueUrlAsync(client, queueUrl, cancellationToken))
            {
                deleted.Add(queueUrl.Split('/')[^1]);
            }
        }
        return [.. deleted];
    }

    internal static async Task<int> DeleteQueueUrlsAsync(IEnumerable<string> queueUrls, CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            return 0;
        }
        using var client = CreateClient();
        var deleted = 0;
        foreach (var queueUrl in queueUrls)
        {
            if (await DeleteQueueUrlAsync(client, queueUrl, cancellationToken))
            {
                deleted++;
            }
        }
        return deleted;
    }

    internal static string[] FindOrphanedQueueUrls(IEnumerable<string> queueUrls, IEnumerable<string> activeDatabases)
    {
        var activePrefixes = activeDatabases
            .Where(db => !db.StartsWith("emsmart_tpl_", StringComparison.OrdinalIgnoreCase))
            .Select(QueuePrefix)
            .ToHashSet(StringComparer.Ordinal);
        return queueUrls
            .Where(url =>
            {
                var name = url.Split('/')[^1];
                return name.StartsWith("local-", StringComparison.Ordinal) &&
                    !activePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
            })
            .ToArray();
    }

    private static HttpClient CreateClient() =>
        new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };

    private static async Task EnsureBucketAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var bucketRequest = new HttpRequestMessage(HttpMethod.Put, $"{Url}/{Bucket}");
        Authorize(bucketRequest, "s3");
        using var bucketResponse = await client.SendAsync(bucketRequest, cancellationToken);
        if (!bucketResponse.IsSuccessStatusCode && bucketResponse.StatusCode != HttpStatusCode.Conflict)
        {
            throw new CliException($"Floci bucket {Bucket} failed: HTTP {(int)bucketResponse.StatusCode}");
        }
    }

    private async Task<int> PutBucketNotificationsAsync(
        HttpClient client, string db, IReadOnlyDictionary<string, string> queues, CancellationToken cancellationToken)
    {
        var (xml, count) = BuildBucketNotificationXml(db, queues, ExternalImportFolder(backend));
        if (count == 0)
        {
            return 0;
        }
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Url}/{Bucket}?notification")
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        };
        Authorize(request, "s3");
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new CliException($"Floci bucket notification setup on {Bucket} failed: HTTP {(int)response.StatusCode} {body[..Math.Min(300, body.Length)]}");
        }
        return count;
    }

    private static async Task<string[]> ListQueueUrlsAsync(HttpClient client, string prefix, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url + "/")
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { QueueNamePrefix = prefix }))
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(SqsContentType);
        request.Headers.Add("X-Amz-Target", "AmazonSQS.ListQueues");
        Authorize(request, "sqs");
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return node?["QueueUrls"] is JsonArray arr
            ? arr.Select(item => item?.GetValue<string>()).Where(url => !string.IsNullOrEmpty(url)).Select(url => url!).ToArray()
            : [];
    }

    private static async Task<bool> DeleteQueueUrlAsync(HttpClient client, string queueUrl, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url + "/")
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { QueueUrl = queueUrl }))
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(SqsContentType);
        request.Headers.Add("X-Amz-Target", "AmazonSQS.DeleteQueue");
        Authorize(request, "sqs");
        using var response = await client.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<object> ProvisionAsync(string db, bool skipBr, CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            output.Info("WARNING: Floci (local-development-aws-1) is not running; skipped queue/bucket/secret provisioning.");
            return new { skipped = "floci not running" };
        }

        using var client = CreateClient();
        try
        {
            var prefix = QueuePrefix(db);
            var queues = QueueNames(backend);
            var names = ScopedQueueNames(db, queues.Values);
            foreach (var name in names)
            {
                object body = name.EndsWith(".fifo", StringComparison.Ordinal)
                    ? new { QueueName = name, Attributes = new { FifoQueue = "true" } }
                    : new { QueueName = name };
                await CallAsync("sqs", "AmazonSQS.CreateQueue", body, SqsContentType);
            }

            var queueCount = names.Length;
            if (!skipBr && queues.TryGetValue("billing-rules-v2-queue", out var billingQueue))
            {
                var dlq = prefix + billingQueue + "-dlq";
                await CallAsync("sqs", "AmazonSQS.CreateQueue", new { QueueName = dlq }, SqsContentType);
                await CallAsync("sqs", "AmazonSQS.SetQueueAttributes", new
                {
                    QueueUrl = $"{Url}/{Account}/{prefix}{billingQueue}",
                    Attributes = new
                    {
                        VisibilityTimeout = "30",
                        RedrivePolicy = JsonSerializer.Serialize(new
                        {
                            deadLetterTargetArn = $"arn:aws:sqs:us-east-1:{Account}:{dlq}",
                            maxReceiveCount = 5
                        })
                    }
                }, SqsContentType);
                queueCount++;
            }

            await EnsureBucketAsync(client, cancellationToken);

            var notifications = await PutBucketNotificationsAsync(client, db, queues, cancellationToken);

            var secrets = ReadSettings(Path.Combine(toolingRoot, "development", "local-development", "secrets.json"));
            foreach (var (name, value) in secrets)
            {
                await CallAsync("secretsmanager", "secretsmanager.CreateSecret",
                    new { Name = $"emsmart-local/{name}", SecretString = JsonSerializer.Serialize(value) }, "application/x-amz-json-1.1");
            }
            return new { queues = queueCount, bucket = Bucket, notifications, secrets = secrets.Count, prefix };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CliException("Timed out provisioning local Floci resources.");
        }

        async Task CallAsync(string service, string target, object body, string contentType)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url + "/")
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body))
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            request.Headers.Add("X-Amz-Target", target);
            Authorize(request, service);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!payload.Contains("Exists", StringComparison.Ordinal) && !payload.Contains("AlreadyOwned", StringComparison.Ordinal))
                {
                    throw new CliException($"Floci {target} failed: {payload[..Math.Min(300, payload.Length)]}");
                }
            }
        }
    }

    private static void Authorize(HttpRequestMessage request, string service) =>
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential=test/20260101/us-east-1/{service}/aws4_request, SignedHeaders=host, Signature=local");
}
