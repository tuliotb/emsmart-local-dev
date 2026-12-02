using Amazon.SQS;
using Amazon.SQS.Model;

namespace AuditInbox;

public sealed record InboxOptions(string QueueUrl, string DataDirectory);

public sealed class ConsumerStatus
{
    private readonly object sync = new();
    private string state = "Starting";
    private string? error;
    private DateTimeOffset? lastPoll;

    public object Snapshot()
    {
        lock (sync)
        {
            return new { state, error, lastPoll };
        }
    }

    public void Update(string value, string? failure = null)
    {
        lock (sync)
        {
            state = value;
            error = failure;
            if (failure is null)
            {
                lastPoll = DateTimeOffset.UtcNow;
            }
        }
    }
}

public sealed class AuditConsumer(IAmazonSQS sqs, InboxOptions options, AuditStore store,
    ConsumerStatus status, ILogger<AuditConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = options.QueueUrl,
                    MaxNumberOfMessages = 10,
                    WaitTimeSeconds = 5,
                    VisibilityTimeout = 30,
                    MessageAttributeNames = ["All"],
                    MessageSystemAttributeNames = ["All"]
                }, stoppingToken);
                foreach (var message in response.Messages)
                {
                    await CaptureAndDelete(message, stoppingToken);
                }
                status.Update("Listening");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                status.Update("Retrying", exception.Message);
                logger.LogError(exception, "Audit capture failed; unacknowledged messages remain on the queue");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        status.Update("Stopped");
    }

    public async Task CaptureAndDelete(Message message, CancellationToken cancellationToken)
    {
        // The transaction also stores undecodable messages for inspection. A failed
        // write must never acknowledge a message; a failed delete can safely retry.
        store.Capture(message);
        await sqs.DeleteMessageAsync(options.QueueUrl, message.ReceiptHandle, cancellationToken);
    }
}
