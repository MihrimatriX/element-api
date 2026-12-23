using System.Net;
using System.Text.Json;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using Element.Gateway.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Element.Gateway.Tests;

/// <summary>
/// Checks that clients cannot smuggle gateway-trusted headers (X-User-Id, INTERNAL_API_KEY) to the backends, and that
/// a protected route only reaches the backend with the identity-validated owner.
/// </summary>
public class TrustedHeaderTests
{
    private const string ConfiguredInternalKey = "gateway-internal-key";

    // These tests are about API keys: a reader without a secret accepts no session token.
    private static readonly SessionTokenReader NoSessions = new(new ConfigurationBuilder().Build());

    [Fact]
    public async Task ClientSuppliedTrustHeaders_AreStripped_OnRoutesWithoutApiKey()
    {
        IHeaderDictionary? forwarded = null;
        var middleware = Middleware(ctx => forwarded = ctx.Request.Headers, new FakeKeyDirectory());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/stock/fe";
        context.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        context.Request.Headers["INTERNAL_API_KEY"] = "guessed-key";
        context.Request.Headers["X-Request-Id"] = "keep-me";

        await middleware.InvokeAsync(context);

        forwarded.Should().NotBeNull();
        forwarded!.ContainsKey("X-User-Id").Should().BeFalse();
        forwarded.ContainsKey("INTERNAL_API_KEY").Should().BeFalse();
        forwarded["X-Request-Id"].ToString().Should().Be("keep-me");
    }

    [Fact]
    public async Task ProtectedRoute_ForwardsValidatedOwner_InsteadOfSpoofedUserId()
    {
        var owner = Guid.NewGuid();
        IHeaderDictionary? forwarded = null;
        var middleware = Middleware(ctx => forwarded = ctx.Request.Headers, new FakeKeyDirectory(new ApiKeyOwner(owner, 10)));

        var context = ProtectedRequest();
        context.Request.Headers["X-API-Key"] = ApiKeyTests.Valid;
        context.Request.Headers.Authorization = "Bearer not-for-backends";
        context.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        context.Request.Headers["INTERNAL_API_KEY"] = "guessed-key";

        await middleware.InvokeAsync(context);

        forwarded.Should().NotBeNull();
        forwarded!["X-User-Id"].ToString().Should().Be(owner.ToString());
        forwarded["INTERNAL_API_KEY"].ToString().Should().Be(ConfiguredInternalKey);
        // The credential did its work at the gateway; a backend that logs its headers must not log it.
        forwarded.ContainsKey("X-API-Key").Should().BeFalse();
        forwarded.ContainsKey("Authorization").Should().BeFalse();
        context.Response.Headers.CacheControl.ToString().Should().Be("private, no-store");
    }

    [Fact]
    public async Task ProtectedRoute_WithoutKey_IsRejectedWithJsonProblem_AndNeverReachesBackend()
    {
        var backendCalled = false;
        var middleware = Middleware(_ => backendCalled = true, new FakeKeyDirectory());

        var context = ProtectedRequest();
        context.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        backendCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.Should().Be("application/problem+json");
        context.Response.Headers.CacheControl.ToString().Should().Be("private, no-store");

        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        // Same RFC 7807 shape as the rest of the API: camelCase, instance as a plain path.
        problem.RootElement.GetProperty("title").GetString().Should().Be("Authentication Failed");
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(401);
        problem.RootElement.GetProperty("instance").GetString().Should().Be("/api/v1/orders");
    }

    private static ApiKeyValidationMiddleware Middleware(Action<HttpContext> next, FakeKeyDirectory identity)
    {
        var store = new FakeCallerStore();
        var quota = new CallerQuota(store, new ManualClock());
        return new ApiKeyValidationMiddleware(
            context => { next(context); return Task.CompletedTask; },
            new ApiKeyAuthenticator(store, identity, quota),
            new SessionAuthenticator(store, quota),
            NoSessions,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["INTERNAL_API_KEY"] = ConfiguredInternalKey })
                .Build());
    }

    // A request matched to a YARP route whose metadata says RequireApiKey = "true".
    private static DefaultHttpContext ProtectedRequest()
    {
        var route = new RouteConfig
        {
            RouteId = "orders",
            ClusterId = "order-cluster",
            Metadata = new Dictionary<string, string> { ["RequireApiKey"] = "true" },
        };
        var routeModel = new RouteModel(route, cluster: null, HttpTransformer.Default);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/orders";
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(routeModel), "orders"));
        return context;
    }
}
