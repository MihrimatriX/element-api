using System.Net;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace Element.Gateway.Tests;

/// <summary>
/// Which door each route of the shipped appsettings.json is behind, seen from outside: public, a caller
/// required, or the session handed to identity-service. A route added without a line here fails.
/// </summary>
public sealed class RouteTableTests(RouteTableTests.GatewayFactory gateway) : IClassFixture<RouteTableTests.GatewayFactory>
{
    private const string Public = "public", Caller = "caller", Session = "session";

    public static TheoryData<string, string, string, string, string> Routes => new()
    {
        { "api-info-route", "GET", "/api/v1", "element-cluster", Public },
        { "identity-route", "POST", "/api/v1/auth/login", "identity-cluster", Session },
        { "api-keys-route", "DELETE", "/api/v1/api-keys/7", "identity-cluster", Session },
        { "api-keys-list-route", "GET", "/api/v1/api-keys", "identity-cluster", Session },
        { "webhooks-route", "DELETE", "/api/v1/webhooks/7", "identity-cluster", Session },
        { "webhooks-root-route", "GET", "/api/v1/webhooks", "identity-cluster", Session },
        { "element-history-route", "GET", "/api/v1/elements/fe/history", "element-cluster", Caller },
        { "element-ticker-route", "GET", "/api/v1/elements/fe/ticker", "element-cluster", Public },
        { "element-write-route", "PUT", "/api/v1/elements/fe", "element-cluster", Caller },
        { "element-read-route", "GET", "/api/v1/elements/fe", "element-cluster", Public },
        { "science-route", "GET", "/api/v2/elements/fe", "science-cluster", Public },
        { "categories-route", "GET", "/api/v1/categories/1", "element-cluster", Public },
        { "statistics-route", "GET", "/api/v1/statistics/summary", "element-cluster", Public },
        { "statistics-root-route", "GET", "/api/v1/statistics", "element-cluster", Public },
        { "market-route", "GET", "/api/v1/market/board", "element-cluster", Public },
        { "compounds-root-route", "GET", "/api/v1/compounds", "compound-cluster", Public },
        { "compounds-route", "GET", "/api/v1/compounds/water", "compound-cluster", Public },
        { "element-compounds-route", "GET", "/api/v1/elements/fe/compounds", "compound-cluster", Public },
        { "order-route", "POST", "/api/v1/orders", "order-cluster", Caller },
        { "me-route", "GET", "/api/v1/me/wallet", "wallet-cluster", Caller },
        { "desk-route", "POST", "/api/v1/desk/trades", "wallet-cluster", Caller },
        { "stock-route", "GET", "/api/v1/stock/fe", "inventory-cluster", Public },
        { "shipment-track-route", "GET", "/api/v1/shipments/track/ELE-1", "shipment-cluster", Caller },
        { "status-messages-route", "GET", "/api/v1/status/messages", "notification-cluster", Public },
        { "swagger-root-route", "GET", "/swagger", "element-cluster", Public },
        { "swagger-route", "GET", "/swagger/index.html", "element-cluster", Public },
    };

    private static readonly List<string> RouteIds = Routes.Select(row => (string)row[0]).ToList();

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task EveryRoute_IsBehindTheRightDoor(string route, string method, string path, string cluster, string door)
    {
        using var anonymous = await SendAsync(route, method, path);
        if (door == Caller)
        {
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            anonymous.Headers.Contains("X-Test-Cluster").Should().BeFalse("nobody but a known caller reaches the service");
        }
        else
        {
            anonymous.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var signedIn = await SendAsync(route, method, path, request =>
        {
            request.Headers.Add("Cookie", "element_session=a-token");
            request.Headers.Add("Sec-Fetch-Site", "same-origin"); // the web app; the cross-origin guard has its own tests
            request.Headers.Add("X-API-Key", ApiKeyTests.Valid);
            // The names a client would have to remove the gateway's own headers with, if hop-by-hop rules let it.
            request.Headers.TryAddWithoutValidation("Connection", "X-User-Id, INTERNAL_API_KEY");
        });
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
        signedIn.Headers.GetValues("X-Test-Cluster").Should().Equal(cluster);
        var seen = signedIn.Headers.GetValues("X-Test-Seen").Single().Split(',');
        seen.Should().NotContain("X-API-Key");
        (seen.Contains("X-User-Id"), seen.Contains("INTERNAL_API_KEY")).Should().Be((door == Caller, door == Caller));
        (seen.Contains("Cookie"), seen.Contains("Authorization")).Should().Be((door == Session, door == Session));
    }

    [Fact]
    public void EveryRoute_IsListedAbove()
    {
        var config = gateway.Services.GetRequiredService<IProxyConfigProvider>().GetConfig();

        config.Routes.Select(route => route.RouteId).Should().BeEquivalentTo(RouteIds);
    }

    [Fact]
    public void EveryService_HasALimitOnSilence_LongerThanTheLiveStreamsHeartbeat()
    {
        var limits = gateway.Services.GetRequiredService<IProxyConfigProvider>().GetConfig().Clusters
            .ToDictionary(cluster => cluster.ClusterId, cluster => cluster.HttpRequest?.ActivityTimeout);

        limits.Values.Should().OnlyContain(limit => limit <= TimeSpan.FromMinutes(1));
        // catalog-service writes a heartbeat into /market/stream every 20 seconds; two may be lost.
        limits["element-cluster"].Should().BeGreaterThan(TimeSpan.FromSeconds(40));
    }

    private async Task<HttpResponseMessage> SendAsync(
        string route, string method, string path, Action<HttpRequestMessage>? change = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        // An address per route, so that this table does not meet the per-IP limits.
        request.Headers.Add("X-Forwarded-For", $"198.51.100.{RouteIds.IndexOf(route) + 1}");
        change?.Invoke(request);
        return await gateway.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(request);
    }

    /// <summary>The gateway with its shipped routes; Redis and identity-service are fakes, the backends say what they were sent.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
        {
            var store = new FakeCallerStore();
            services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
            services.AddSingleton<IRememberedKeys>(store);
            services.AddSingleton<IEndedSessions>(store);
            services.AddSingleton<IRequestCounter>(store);
            services.AddSingleton<IApiKeyDirectory>(new FakeKeyDirectory(new ApiKeyOwner(Guid.NewGuid(), 1000)));
            services.AddSingleton<IForwarderHttpClientFactory, Backends>();
        });
    }

    private sealed class Backends : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(new Backend(context.ClusterId));
    }

    private sealed class Backend(string cluster) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            response.Headers.Add("X-Test-Cluster", cluster);
            response.Headers.Add("X-Test-Seen", string.Join(',', request.Headers.Select(header => header.Key)));
            return Task.FromResult(response);
        }
    }
}
