using System.Net;
using System.Text;
using Element.Services.Notification.API.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Element.Services.UnitTests.Notification;

/// <summary>Finding 14: messages parked in *_failed / *_error queues are counted and reported.</summary>
public class ParkedMessageMonitorTests
{
    private const string BrokerList = """
        [
          {"name":"wallet-service","messages":3},
          {"name":"wallet-service_failed","messages":2},
          {"name":"inventory-service_failed","messages":0},
          {"name":"notification-order-updates_error","messages":1},
          {"name":"notification-price-updates_skipped","messages":0},
          {"name":"order-service-saga","messages":7},
          {"name":"catalog-starting_error"}
        ]
        """;

    [Theory]
    [InlineData("wallet-service_failed", true)]
    [InlineData("notification-order-updates_error", true)]
    [InlineData("notification-price-updates_skipped", true)]
    [InlineData("wallet-service", false)]
    [InlineData("order-service-saga", false)]
    [InlineData("failed_orders", false)]
    public void IsParkingQueue_LooksAtTheSuffixOnly(string name, bool expected) =>
        Assert.Equal(expected, ParkedMessageMonitor.IsParkingQueue(name));

    [Fact]
    public async Task Read_CountsOnlyParkingQueues_AndSaysParked()
    {
        var (monitor, _, _) = Create(BrokerList);

        var report = await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);

        Assert.True(report.BrokerReachable);
        Assert.Equal("parked", report.Status);
        Assert.Equal(3, report.Total);
        Assert.Equal(
            [
                new ParkedQueue("catalog-starting_error", 0),
                new ParkedQueue("inventory-service_failed", 0),
                new ParkedQueue("notification-order-updates_error", 1),
                new ParkedQueue("notification-price-updates_skipped", 0),
                new ParkedQueue("wallet-service_failed", 2),
            ],
            report.Queues);
    }

    [Fact]
    public async Task Read_SaysOk_WhenEveryParkingQueueIsEmpty()
    {
        var (monitor, _, _) = Create("""[{"name":"wallet-service_failed","messages":0},{"name":"wallet-service","messages":9}]""");

        var report = await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);

        Assert.Equal("ok", report.Status);
        Assert.Equal(0, report.Total);
    }

    [Fact]
    public async Task Read_SaysUnknown_WhenTheBrokerCannotBeAsked()
    {
        var (monitor, _, _) = Create(status: HttpStatusCode.Unauthorized);

        var report = await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);

        Assert.False(report.BrokerReachable);
        Assert.Equal("unknown", report.Status);
        Assert.Empty(report.Queues);
    }

    [Fact]
    public async Task Read_AsksTheBrokerOnce_WhileTheAnswerIsFresh()
    {
        var (monitor, handler, time) = Create(BrokerList);

        await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);
        time.Advance(ParkedMessageMonitor.CacheLifetime - TimeSpan.FromSeconds(1));
        await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);
        Assert.Equal(1, handler.Calls);

        time.Advance(TimeSpan.FromSeconds(1));
        await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Client_UsesTheBrokerUser_AndOnlyAsksForNameAndCount()
    {
        var (monitor, handler, _) = Create(BrokerList);

        await monitor.ReadAsync(CancellationToken.None).WaitAsync(WebhookPipeline.Limit);

        Assert.Equal("http://rabbitmq:15672/api/queues?columns=name,messages", handler.LastUri?.ToString());
        Assert.Equal("Basic", handler.LastAuthorization?.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("element:s3cret")), handler.LastAuthorization?.Parameter);
    }

    [Fact]
    public void Client_PrefersAnExplicitManagementUrl()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMQ:Host"] = "rabbitmq",
            ["RabbitMQ:ManagementUrl"] = "https://broker.internal:15671/",
        }).Build();
        var client = new HttpClient();

        ParkedMessageMonitor.ConfigureClient(client, configuration);

        Assert.Equal("https://broker.internal:15671/", client.BaseAddress?.ToString());
    }

    private static (ParkedMessageMonitor Monitor, StubHandler Handler, ManualTime Time) Create(
        string body = "[]", HttpStatusCode status = HttpStatusCode.OK)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMQ:Host"] = "rabbitmq",
            ["RabbitMQ:Username"] = "element",
            ["RabbitMQ:Password"] = "s3cret",
        }).Build();

        var handler = new StubHandler(body, status);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(ParkedMessageMonitor.ClientName)).Returns(() =>
        {
            var client = new HttpClient(handler, disposeHandler: false);
            ParkedMessageMonitor.ConfigureClient(client, configuration);
            return client;
        });

        var time = new ManualTime();
        var monitor = new ParkedMessageMonitor(factory.Object, time, NullLogger<ParkedMessageMonitor>.Instance);
        return (monitor, handler, time);
    }

    private sealed class StubHandler(string body, HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Uri? LastUri { get; private set; }
        public System.Net.Http.Headers.AuthenticationHeaderValue? LastAuthorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUri = request.RequestUri;
            LastAuthorization = request.Headers.Authorization;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
