using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;
using Element.Services.Notification.API.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Notification;

/// <summary>
/// The client that reads the subscriptions, over real HTTP on local ports. Its requests carry INTERNAL_API_KEY and
/// its answers the signing secrets, so they may go to identity-service and nowhere else.
/// </summary>
public class IdentitySubscriptionDirectoryTests
{
    private const string InternalKey = "INTERNAL_API_KEY";

    [Fact]
    public async Task ARedirect_IsAFailedRead_AndTheKeyDoesNotTravelOn()
    {
        await using var elsewhere = await LocalServer.StartAsync(answer => answer.WriteAsync("[]"));
        await using var identity = await LocalServer.StartAsync(answer =>
        {
            answer.Redirect(elsewhere.Url + "/list", permanent: false, preserveMethod: true);
            return Task.CompletedTask;
        });
        await using var services = Services(identity.Url);

        var failure = await Record.ExceptionAsync(() => ReadAsync(services));

        Assert.Equal(["internal-key"], identity.KeysReceived);
        Assert.Empty(elsewhere.KeysReceived);
        Assert.IsType<HttpRequestException>(failure); // so the broker keeps the event
    }

    [Fact]
    public async Task ASystemProxy_IsNotUsed()
    {
        await using var proxy = await LocalServer.StartAsync(answer => answer.WriteAsync("[]"));
        await using var identity = await LocalServer.StartAsync(answer => answer.WriteAsync("[]"));
        await using var services = Services(identity.Url);
        var systemProxy = HttpClient.DefaultProxy;
        try
        {
            // Only for this address: other tests use HTTP at the same time.
            HttpClient.DefaultProxy = new ProxyFor(new Uri(identity.Url), new Uri(proxy.Url));
            Assert.Empty(await ReadAsync(services));
        }
        finally
        {
            HttpClient.DefaultProxy = systemProxy;
        }

        Assert.Empty(proxy.KeysReceived);
        Assert.Equal(["internal-key"], identity.KeysReceived);
    }

    [Fact]
    public async Task AnIdentityServiceThatDoesNotAnswer_IsGivenUpAfterFourSeconds()
    {
        // Every event asks for the list first. With the client's default of 100 seconds a hanging identity-service
        // would keep all places busy, and a shutdown would find reads that end long after the container is killed.
        using var pipeline = new WebhookPipeline(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return WebhookPipeline.Json(Array.Empty<object>());
        }), StubHandler.Accepting);
        var waited = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Guid.NewGuid(), default));

        Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(3.5), TimeSpan.FromSeconds(10));
    }

    private static Task<IReadOnlyList<WebhookSubscription>> ReadAsync(ServiceProvider services) =>
        services.GetRequiredService<ISubscriptionDirectory>().OfCustomerAsync("order.updated", Guid.NewGuid(), default);

    /// <summary>The registration of the service with its own HTTP handlers.</summary>
    private static ServiceProvider Services(string identityUrl) => new ServiceCollection()
        .AddLogging()
        .AddSingleton(TimeProvider.System)
        .AddWebhookDelivery(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IdentityServiceInternalUrl"] = identityUrl,
            [InternalKey] = "internal-key",
        }).Build())
        .BuildServiceProvider();

    private sealed class ProxyFor(Uri destination, Uri proxy) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        public Uri? GetProxy(Uri uri) => IsBypassed(uri) ? null : proxy;

        public bool IsBypassed(Uri uri) => uri.Authority != destination.Authority;
    }

    /// <summary>A server on a free local port that notes the internal key of every request.</summary>
    private sealed class LocalServer(WebApplication app, ConcurrentQueue<string> keys) : IAsyncDisposable
    {
        public string Url => app.Urls.Single();

        public IReadOnlyCollection<string> KeysReceived => keys;

        public static async Task<LocalServer> StartAsync(Func<HttpResponse, Task> answer)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var app = builder.Build();
            var keys = new ConcurrentQueue<string>();
            app.Run(context =>
            {
                keys.Enqueue(context.Request.Headers[InternalKey].ToString());
                context.Response.ContentType = "application/json";
                return answer(context.Response);
            });
            await app.StartAsync();
            return new LocalServer(app, keys);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}
