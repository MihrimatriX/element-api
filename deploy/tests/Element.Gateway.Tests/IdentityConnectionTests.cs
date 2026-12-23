using System.Net;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Element.Gateway.Tests;

/// <summary>The one call that carries a customer's raw API key goes to identity-service and nowhere else. Real sockets.</summary>
[Collection(ProcessEnvironment.Name)] // the proxy is a setting of the whole process
public class IdentityConnectionTests
{
    private readonly FakeCallerStore _store = new();

    [Fact]
    public async Task ARedirect_IsNotFollowed()
    {
        await using var elsewhere = await Server.StartAsync(_ => Task.CompletedTask);
        await using var identity = await Server.StartAsync(context =>
        {
            // 307 asks for the same request again, with the key in its body.
            context.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
            context.Response.Headers.Location = $"{elsewhere.Address}/";
            return Task.CompletedTask;
        });

        (await CallAsync(identity)).Should().Be(HttpStatusCode.ServiceUnavailable);

        (identity.Requests, elsewhere.Requests).Should().Be((1, 0));
    }

    [Fact]
    public async Task AProxyOfTheMachine_IsNotUsed()
    {
        await using var proxy = await Server.StartAsync(_ => Task.CompletedTask);
        await using var identity = await Server.StartAsync(Owner);
        var before = HttpClient.DefaultProxy;
        try
        {
            HttpClient.DefaultProxy = new WebProxy(proxy.Address); // what HTTP_PROXY sets

            // Accepted, and sent on to a service that is not there.
            (await CallAsync(identity)).Should().Be(HttpStatusCode.BadGateway);
        }
        finally
        {
            HttpClient.DefaultProxy = before;
        }

        (identity.Requests, proxy.Requests).Should().Be((1, 0));
    }

    [Fact]
    public async Task AGatewayThatIdentityRefuses_BlamesNoCustomer_AndRemembersNothing()
    {
        await using var identity = await Server.StartAsync(context =>
            Results.Problem("INTERNAL_API_KEY required.", statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context));

        (await CallAsync(identity)).Should().Be(HttpStatusCode.ServiceUnavailable);

        _store.Keys.Should().BeEmpty();
        _store.Counted.Should().BeEmpty();
    }

    private static Task Owner(HttpContext context) =>
        context.Response.WriteAsJsonAsync(new { userId = Guid.NewGuid(), isActive = true, rateLimitTps = 10 });

    private async Task<HttpStatusCode> CallAsync(Server identity)
    {
        await using var gateway = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("IdentityServiceInternalUrl", identity.Address);
            builder.UseSetting("ReverseProxy:Clusters:order-cluster:Destinations:destination1:Address", "http://127.0.0.1:1");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
                services.AddSingleton<IRememberedKeys>(_store);
                services.AddSingleton<IRequestCounter>(_store);
            });
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
        request.Headers.Add("X-API-Key", ApiKeyTests.Valid);

        using var response = await gateway.CreateClient().SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>An HTTP server on a free port that counts what it is asked.</summary>
    private sealed class Server(WebApplication app) : IAsyncDisposable
    {
        private int _requests;

        public string Address => app.Urls.Single();

        public int Requests => _requests;

        public static async Task<Server> StartAsync(RequestDelegate answer)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var server = new Server(builder.Build());
            await server.RunAsync(answer);
            return server;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();

        private Task RunAsync(RequestDelegate answer)
        {
            app.Run(context =>
            {
                Interlocked.Increment(ref _requests);
                return answer(context);
            });
            return app.StartAsync();
        }
    }
}
