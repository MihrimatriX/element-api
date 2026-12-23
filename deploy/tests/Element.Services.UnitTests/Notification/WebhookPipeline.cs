using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Web;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;
using Element.Services.Notification.API.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Notification;

/// <summary>
/// The webhook delivery as the service registers it, with two HTTP handlers in the place of the network: one plays
/// identity-service's list, the other the customers' servers.
/// </summary>
internal sealed class WebhookPipeline : IDisposable
{
    /// <summary>What a test waits for ends far sooner. When it never would, the test fails instead of holding up the run.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly ServiceProvider _provider;

    public WebhookPipeline(StubHandler identity, StubHandler customers, TimeProvider? clock = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(new WarningLog(Warnings))).AddSingleton(clock ?? TimeProvider.System);
        services.AddWebhookDelivery(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IdentityServiceInternalUrl"] = "http://identity.test:8080/",
            ["INTERNAL_API_KEY"] = "internal-key",
        }).Build());
        services.AddHttpClient(IdentitySubscriptionDirectory.ClientName).ConfigurePrimaryHttpMessageHandler(() => identity);
        services.AddHttpClient(HttpWebhookSender.ClientName).ConfigurePrimaryHttpMessageHandler(() => customers);
        _provider = services.BuildServiceProvider();
    }

    public WebhookPipeline(
        Func<HttpRequestMessage, HttpResponseMessage> identity,
        Func<HttpRequestMessage, HttpResponseMessage> customers,
        TimeProvider? clock = null)
        : this(new StubHandler(identity), new StubHandler(customers), clock)
    {
    }

    /// <summary>The text of every warning the delivery wrote.</summary>
    public ConcurrentQueue<string> Warnings { get; } = new();

    public CustomerFanout Customer => _provider.GetRequiredService<CustomerFanout>();

    public BroadcastFanout Broadcast => _provider.GetRequiredService<BroadcastFanout>();

    public IWebhookSender Sender => _provider.GetRequiredService<IWebhookSender>();

    /// <summary>One event for one customer.</summary>
    public Task PublishAsync(WebhookMessage message, Guid customerId, CancellationToken ct) =>
        Customer.PublishAsync(message, customerId, ct).WaitAsync(Limit, CancellationToken.None);

    /// <summary>One round of an event for everybody.</summary>
    public Task<BroadcastResult> BroadcastAsync(CancellationToken ct = default) =>
        Broadcast.PublishAsync(new WebhookMessage("price.updated", new { }, deliveryId: null), ct).WaitAsync(Limit, CancellationToken.None);

    public static WebhookMessage OrderUpdate(Guid? deliveryId = null) => new("order.updated", new { }, deliveryId);

    /// <summary><paramref name="count"/> subscriptions in the order identity-service pages them: by id.</summary>
    public static List<WebhookSubscription> Subscriptions(int count) =>
        Enumerable.Range(0, count)
            .Select(_ => Guid.NewGuid())
            .Order()
            .Select(id => new WebhookSubscription(id, $"https://8.8.8.8/hook/{id:N}", "s"))
            .ToList();

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    public static HttpResponseMessage Json(object rows) => new(HttpStatusCode.OK) { Content = JsonContent.Create(rows) };

    public void Dispose() => _provider.Dispose();

    private sealed class WarningLog(ConcurrentQueue<string> warnings) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                warnings.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Disposes a test bus. That waits for its consumers, also for one that never returns; hence the limit.</summary>
internal sealed class LimitedStop(ServiceProvider provider) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => new(provider.DisposeAsync().AsTask().WaitAsync(WebhookPipeline.Limit));
}

/// <summary>An HTTP handler that a test plays; it must be safe to share, because the client factory never disposes it here.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
        : this((request, _) => Task.FromResult(send(request)))
    {
    }

    /// <summary>A server that answers every request with 204.</summary>
    public static StubHandler Accepting => new(_ => WebhookPipeline.Status(HttpStatusCode.NoContent));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}

/// <summary>identity-service's internal list: pages by id, like the real one, and remembers what it was asked.</summary>
internal sealed class PagedIdentity(IReadOnlyList<WebhookSubscription> subscriptions)
{
    public List<System.Collections.Specialized.NameValueCollection> Requests { get; } = [];

    public HttpResponseMessage Handle(HttpRequestMessage request)
    {
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        Requests.Add(query);
        var after = query["after"] is { } cursor ? Guid.Parse(cursor) : (Guid?)null;
        return WebhookPipeline.Json(subscriptions
            .Where(subscription => after is null || subscription.Id.CompareTo(after.Value) > 0)
            .Take(int.Parse(query["limit"] ?? "100"))
            .Select(subscription => new { id = subscription.Id, url = subscription.Url, secret = subscription.Secret, events = query["event"] }));
    }
}
