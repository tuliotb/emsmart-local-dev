using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using EMSmart.Seeder.Scenarios;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class WebHostSecurityTests
{
    [Fact]
    public async Task RunEndpoint_RequiresJsonSameOriginAndCsrfToken()
    {
        var port = GetAvailablePort();
        using var cancellation = new CancellationTokenSource();
        using var host = new WebHost(port, new ScenarioCatalog());
        var hostTask = host.StartAsync(cancellation.Token);

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            var html = await client.GetStringAsync("/");
            var tokenMatch = Regex.Match(html, "<meta name=\"csrf-token\" content=\"([A-F0-9]{64})\" />");
            Assert.True(tokenMatch.Success, "The UI must receive a per-process CSRF token.");
            var token = tokenMatch.Groups[1].Value;

            using var wrongContentType = new HttpRequestMessage(HttpMethod.Post, "/api/run")
            {
                Content = new StringContent("{}", Encoding.UTF8, "text/plain")
            };
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.SendAsync(wrongContentType)).StatusCode);

            using var hostileOrigin = CreateJsonRequest(token, "http://malicious.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(hostileOrigin)).StatusCode);

            using var missingToken = CreateJsonRequest(null, $"http://127.0.0.1:{port}");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(missingToken)).StatusCode);

            using var allowedRequest = CreateJsonRequest(token, $"http://127.0.0.1:{port}");
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(allowedRequest)).StatusCode);
        }
        finally
        {
            cancellation.Cancel();
            await hostTask;
        }
    }

    private static HttpRequestMessage CreateJsonRequest(string? token, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/run")
        {
            Content = JsonContent.Create(new { })
        };
        request.Headers.Add("Origin", origin);
        if (token is not null)
        {
            request.Headers.Add("X-EMSmart-CSRF-Token", token);
        }

        return request;
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}