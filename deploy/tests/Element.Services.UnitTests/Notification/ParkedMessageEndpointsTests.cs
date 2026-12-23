using System.Net;
using System.Text;
using Element.Services.Notification.API.Monitoring;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Notification;

/// <summary>What an uptime monitor and an operator get, over real HTTP on a free local port.</summary>
public class ParkedMessageEndpointsTests
{
    private const string Parked = """[{"name":"wallet-service_failed","messages":2},{"name":"wallet-service","messages":9}]""";
    private const string Empty = """[{"name":"wallet-service_failed","messages":0}]""";

    [Theory]
    [InlineData(Parked, 503, "parked", 2, """[{"name":"wallet-service_failed","messages":2}]""")]
    [InlineData(Empty, 200, "ok", 0, """[{"name":"wallet-service_failed","messages":0}]""")]
    [InlineData(null, 503, "unknown", 0, "[]")] // a broker that does not answer
    public async Task BothAnswers_SayTheSame_AndOnlyTheInternalOneNamesTheQueues(
        string? brokerAnswer, int expectedStatus, string status, int parked, string queues)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        builder.Services.AddParkedMessageMonitor(builder.Configuration);
        builder.Services.AddHttpClient(ParkedMessageMonitor.ClientName).ConfigurePrimaryHttpMessageHandler(() => new StubHandler(_ =>
            brokerAnswer is null
                ? WebhookPipeline.Status(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(brokerAnswer, Encoding.UTF8, "application/json") }));
        await using var app = builder.Build();
        app.MapParkedMessageEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var internalAnswer = await client.GetAsync("/health/parked");
        using var publicAnswer = await client.GetAsync("/api/v1/status/messages");

        var summary = $"\"status\":\"{status}\",\"parkedMessages\":{parked},\"checkedAt\":\"2026-12-04T09:00:00+00:00\"";
        Assert.Equal((expectedStatus, expectedStatus), ((int)internalAnswer.StatusCode, (int)publicAnswer.StatusCode));
        Assert.Equal($"{{{summary},\"queues\":{queues}}}", await internalAnswer.Content.ReadAsStringAsync());
        Assert.Equal($"{{{summary}}}", await publicAnswer.Content.ReadAsStringAsync());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    }
}
