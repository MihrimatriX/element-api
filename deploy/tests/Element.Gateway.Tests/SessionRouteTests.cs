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
/// What the gateway does with the web session's cookies on each kind of route (ADR 0009): a protected route
/// accepts the access cookie in place of an API key, an identity-service route gets it as a Bearer header, and
/// no other backend sees a cookie.
/// </summary>
public class SessionRouteTests
{
    private const string InternalKey = "gateway-internal-key";
    private static readonly Guid Account = SessionTokenReaderTests.Account;
    private static readonly Guid Session = SessionTokenReaderTests.Session;

    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["INTERNAL_API_KEY"] = InternalKey,
            ["JwtSettings:Secret"] = SessionTokenReaderTests.Secret.PadRight(64, '!'),
        })
        .Build();

    private static readonly SessionTokenReader Tokens = new(Config);

    [Fact]
    public async Task ProtectedRoute_WithTheAccessCookie_ForwardsTheAccount_AndKeepsTheCookieFromTheBackend()
    {
        var store = new FakeCallerStore();
        var identity = new FakeKeyDirectory();
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}; theme=dark";
        context.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();

        var forwarded = await RunAsync(context, store, identity);

        forwarded.Should().NotBeNull();
        forwarded!["X-User-Id"].ToString().Should().Be(Account.ToString());
        forwarded["INTERNAL_API_KEY"].ToString().Should().Be(InternalKey);
        forwarded.ContainsKey("Cookie").Should().BeFalse();
        forwarded.ContainsKey("Authorization").Should().BeFalse();
        context.Response.Headers.CacheControl.ToString().Should().Be("private, no-store");
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("10");
        context.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("9");
        store.Counted.Should().Equal($"user:{Account:N}");
        identity.Asked.Should().Be(0);
    }

    [Fact]
    public async Task ProtectedRoute_RefusesASessionThatIdentityMarkedAsEnded()
    {
        var store = new FakeCallerStore();
        store.EndedSessions.Add(Session);
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        context.Response.Body = new MemoryStream();

        var forwarded = await RunAsync(context, store);

        forwarded.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await DetailAsync(context)).Should().Be("Session expired. Sign in again.");
        store.Counted.Should().BeEmpty();
    }

    [Theory]
    [InlineData(-5, "ElementGateway")]
    [InlineData(15, "SomeoneElse")]
    public async Task ProtectedRoute_RefusesATokenThatRanOutOrWasNotIssuedHere(double validForMinutes, string issuer)
    {
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie =
            $"element_session={SessionTokenReaderTests.Mint(validForMinutes: validForMinutes, issuer: issuer)}";
        context.Response.Body = new MemoryStream();

        var forwarded = await RunAsync(context, new FakeCallerStore());

        forwarded.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await DetailAsync(context)).Should().Be("Session expired. Sign in again.");
    }

    [Fact]
    public async Task ProtectedRoute_TakesTheApiKey_WhenBothAreSent()
    {
        var keyOwner = Guid.NewGuid();
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        context.Request.Headers["X-API-Key"] = ApiKeyTests.Valid;

        var forwarded = await RunAsync(context, new FakeCallerStore(), new FakeKeyDirectory(new ApiKeyOwner(keyOwner, 10)));

        forwarded!["X-User-Id"].ToString().Should().Be(keyOwner.ToString());
        forwarded.ContainsKey("Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task ProtectedRoute_Answers429_OverTheAccountsLimit_And503_WhenRedisIsAway()
    {
        var overTheLimit = Routed("RequireApiKey");
        overTheLimit.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        (await RunAsync(overTheLimit, new FakeCallerStore { AlreadyUsed = SessionAuthenticator.RequestsPerSecond })).Should().BeNull();
        overTheLimit.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        overTheLimit.Response.Headers.RetryAfter.ToString().Should().Be("1");
        overTheLimit.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("10");
        overTheLimit.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("0");

        // Fail closed, like an API key: no Redis, no quota, no request.
        var withoutRedis = Routed("RequireApiKey");
        withoutRedis.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        (await RunAsync(withoutRedis, new FakeCallerStore { Down = true })).Should().BeNull();
        withoutRedis.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        withoutRedis.Response.Headers.RetryAfter.ToString().Should().Be("5");
        withoutRedis.Response.Headers.ContainsKey("X-RateLimit-Limit").Should().BeFalse();
    }

    [Fact]
    public async Task IdentityRoute_GetsTheAccessCookieAsABearerHeader_AndKeepsTheCookies()
    {
        var token = SessionTokenReaderTests.Mint();
        var context = Routed("ForwardSession", path: "/api/v1/auth/session/refresh");
        context.Request.Headers.Cookie = $"element_session={token}; element_refresh=ele_rt_example";
        context.Request.Headers["X-API-Key"] = ApiKeyTests.Valid;

        var forwarded = await RunAsync(context, Unused);

        forwarded!.Authorization.ToString().Should().Be($"Bearer {token}");
        // The session endpoints read the refresh cookie themselves.
        forwarded.Cookie.ToString().Should().Contain("element_refresh=ele_rt_example");
        forwarded.ContainsKey("X-API-Key").Should().BeFalse();
        forwarded.ContainsKey("X-User-Id").Should().BeFalse();
        forwarded.ContainsKey("INTERNAL_API_KEY").Should().BeFalse();
    }

    [Fact]
    public async Task IdentityRoute_KeepsABearerTheCallerSent()
    {
        var context = Routed("ForwardSession", path: "/api/v1/api-keys");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        context.Request.Headers.Authorization = "Bearer token-of-a-script";

        var forwarded = await RunAsync(context, Unused);

        forwarded!.Authorization.ToString().Should().Be("Bearer token-of-a-script");
    }

    [Fact]
    public async Task IdentityRoute_WithoutACookie_IsForwardedAsItCame()
    {
        var context = Routed("ForwardSession", path: "/api/v1/auth/login");

        var forwarded = await RunAsync(context, Unused);

        forwarded!.ContainsKey("Authorization").Should().BeFalse();
    }

    [Fact]
    public async Task PublicRoute_NeverPassesCredentialsOn()
    {
        var context = Routed(marker: null, path: "/api/v1/elements/fe");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}; element_refresh=ele_rt_example";
        context.Request.Headers["X-API-Key"] = ApiKeyTests.Valid;
        context.Request.Headers.Authorization = "Bearer token-of-a-script";

        var forwarded = await RunAsync(context, Unused);

        forwarded.Should().NotBeNull();
        forwarded!.ContainsKey("Cookie").Should().BeFalse();
        forwarded.ContainsKey("Authorization").Should().BeFalse();
        forwarded.ContainsKey("X-API-Key").Should().BeFalse();
        forwarded.ContainsKey("X-User-Id").Should().BeFalse();
    }

    [Theory]
    [InlineData("True")] // what "RequireApiKey": true in appsettings.json becomes
    [InlineData("TRUE")]
    [InlineData("yes")]
    [InlineData("")]
    public async Task ARouteThatNamesTheRequirement_IsProtected_HoweverItIsSpelled(string value)
    {
        var context = Routed("RequireApiKey", value: value);

        (await RunAsync(context, Unused)).Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("False")]
    public async Task ARouteCanSayThatItNeedsNoCaller(string value) =>
        (await RunAsync(Routed("RequireApiKey", value: value), Unused)).Should().NotBeNull();

    /// <summary>For the routes that must not ask Redis or identity-service anything: both would fail.</summary>
    private static FakeCallerStore Unused => new() { Down = true };

    /// <summary>Runs the middleware and returns the headers the backend would have received, or null when it was not reached.</summary>
    private static async Task<IHeaderDictionary?> RunAsync(
        DefaultHttpContext context, FakeCallerStore store, FakeKeyDirectory? identity = null)
    {
        IHeaderDictionary? forwarded = null;
        var quota = new CallerQuota(store, new ManualClock());
        var middleware = new ApiKeyValidationMiddleware(
            ctx => { forwarded = ctx.Request.Headers; return Task.CompletedTask; },
            new ApiKeyAuthenticator(store, identity ?? FakeKeyDirectory.Down, quota),
            new SessionAuthenticator(store, quota),
            Tokens,
            Config);

        await middleware.InvokeAsync(context);
        return forwarded;
    }

    private static async Task<string?> DetailAsync(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        return problem.RootElement.GetProperty("detail").GetString();
    }

    // A request matched to a YARP route that carries the given marker in its metadata, or none.
    private static DefaultHttpContext Routed(string? marker, string path = "/api/v1/orders", string value = "true")
    {
        var route = new RouteConfig
        {
            RouteId = "route",
            ClusterId = "cluster",
            Metadata = marker is null ? null : new Dictionary<string, string> { [marker] = value },
        };
        var routeModel = new RouteModel(route, cluster: null, HttpTransformer.Default);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(routeModel), "route"));
        return context;
    }
}
