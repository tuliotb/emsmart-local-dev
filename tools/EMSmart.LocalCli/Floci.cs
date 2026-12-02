using System.Net;
using System.Net.Sockets;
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

    public async Task<object> ProvisionAsync(string db, bool skipBr, CancellationToken cancellationToken)
    {
        if (!await ReachableAsync(cancellationToken))
        {
            output.Info("WARNING: Floci (local-development-aws-1) is not running; skipped queue/bucket/secret provisioning.");
            return new { skipped = "floci not running" };
        }

        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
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

            using var bucketRequest = new HttpRequestMessage(HttpMethod.Put, $"{Url}/{Bucket}");
            Authorize(bucketRequest, "s3");
            using var bucketResponse = await client.SendAsync(bucketRequest, cancellationToken);
            if (!bucketResponse.IsSuccessStatusCode && bucketResponse.StatusCode != HttpStatusCode.Conflict)
            {
                throw new CliException($"Floci bucket {Bucket} failed: HTTP {(int)bucketResponse.StatusCode}");
            }

            var secrets = ReadSettings(Path.Combine(toolingRoot, "development", "local-development", "secrets.json"));
            foreach (var (name, value) in secrets)
            {
                await CallAsync("secretsmanager", "secretsmanager.CreateSecret",
                    new { Name = $"emsmart-local/{name}", SecretString = JsonSerializer.Serialize(value) }, "application/x-amz-json-1.1");
            }
            return new { queues = queueCount, bucket = Bucket, secrets = secrets.Count, prefix };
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
