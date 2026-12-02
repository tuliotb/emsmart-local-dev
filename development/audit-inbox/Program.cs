using Amazon.Runtime;
using Amazon.SQS;
using AuditInbox;

var builder = WebApplication.CreateBuilder(args);
var queueUrl = builder.Configuration["AuditInbox:QueueUrl"]
    ?? throw new InvalidOperationException("Set AuditInbox:QueueUrl to the selected Floci audit queue.");
var queue = new Uri(queueUrl);
if (!queue.IsLoopback || queue.Scheme != "http" || queue.Port != 4566)
{
    throw new InvalidOperationException("The audit inbox only consumes local Floci queues on port 4566.");
}
var options = new InboxOptions(queueUrl,
    builder.Configuration["AuditInbox:DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "emsmart-local", "audit-inbox"));
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<AuditStore>();
builder.Services.AddSingleton<ConsumerStatus>();
builder.Services.AddSingleton<IAmazonSQS>(new AmazonSQSClient(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig
{
    ServiceURL = queue.GetLeftPart(UriPartial.Authority),
    AuthenticationRegion = builder.Configuration["AuditInbox:Region"] ?? "us-east-1"
}));
builder.Services.AddHostedService<AuditConsumer>();
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/health", () => Results.Ok());
app.MapGet("/api/status", (ConsumerStatus status) => Results.Ok(new { queueUrl, consumer = status.Snapshot() }));
app.MapGet("/api/events", (HttpRequest request, AuditStore store) =>
{
    try
    {
        return Results.Ok(store.Query(request.Query));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});
app.MapGet("/api/facets", (HttpRequest request, AuditStore store) =>
{
    try
    {
        return Results.Ok(store.Facets(request.Query));
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});
app.MapGet("/api/messages/{id:long}", (long id, AuditStore store) =>
    store.GetMessage(id) is { } message ? Results.Ok(message) : Results.NotFound());
app.Run();

public partial class Program;
