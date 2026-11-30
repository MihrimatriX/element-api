using System.Net;
using System.Text.Json;
using Element.Gateway.Middleware;
using Element.Gateway.Middleware.Sessions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Moq;
using StackExchange.Redis;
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
        var redis = GatewayHandlerTests.RedisWithCounter(1);
        var identity = new Mock<IHttpClientFactory>(MockBehavior.Strict);
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}; theme=dark";
        context.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();

        var forwarded = await RunAsync(context, redis, identity.Object);

        forwarded.Should().NotBeNull();
        forwarded!["X-User-Id"].ToString().Should().Be(Account.ToString());
        forwarded["INTERNAL_API_KEY"].ToString().Should().Be(InternalKey);
        forwarded.ContainsKey("Cookie").Should().BeFalse();
        forwarded.ContainsKey("Authorization").Should().BeFalse();
        context.Response.Headers.CacheControl.ToString().Should().Be("private, no-store");
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("10");
        // The quota is the account's: every tab and browser of one user counts toward the same ten per second.
        redis.Verify(r => r.StringIncrementAsync(
            It.Is<RedisKey>(key => key.ToString().StartsWith($"ratelimit:user:{Account:N}:")), 1, CommandFlags.None), Times.Once);
        // identity-service is not asked: the strict mock would have thrown.
    }

    [Fact]
    public async Task ProtectedRoute_RefusesASessionThatIdentityMarkedAsEnded()
    {
        var redis = GatewayHandlerTests.RedisWithCounter(1);
        redis.Setup(r => r.StringGetAsync($"session:{Session:D}", It.IsAny<CommandFlags>())).ReturnsAsync("ended");
        var context = Routed("RequireApiKey");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        context.Response.Body = new MemoryStream();

        var forwarded = await RunAsync(context, redis);

        forwarded.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await DetailAsync(context)).Should().Be("Session expired. Sign in again.");
        redis.Verify(r => r.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()), Times.Never);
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

        var forwarded = await RunAsync(context, GatewayHandlerTests.RedisWithCounter(1));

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
        context.Request.Headers["X-API-Key"] = GatewayHandlerTests.ValidKey;

        var forwarded = await RunAsync(
            context, GatewayHandlerTests.RedisWithCounter(1), GatewayHandlerTests.IdentityFactory(keyOwner));

        forwarded!["X-User-Id"].ToString().Should().Be(keyOwner.ToString());
        forwarded.ContainsKey("Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task ProtectedRoute_Answers429_OverTheAccountsLimit_AndWhenRedisIsAway()
    {
        var overTheLimit = Routed("RequireApiKey");
        overTheLimit.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        (await RunAsync(overTheLimit, GatewayHandlerTests.RedisWithCounter(SessionValidator.RateLimitTps + 1))).Should().BeNull();
        overTheLimit.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        overTheLimit.Response.Headers.RetryAfter.ToString().Should().Be("1");

        // Fail closed, like an API key: no Redis, no quota, no request.
        var redisAway = new Mock<IDatabase>();
        redisAway.Setup(r => r.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        redisAway.Setup(r => r.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        var withoutRedis = Routed("RequireApiKey");
        withoutRedis.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        (await RunAsync(withoutRedis, redisAway)).Should().BeNull();
        withoutRedis.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task IdentityRoute_GetsTheAccessCookieAsABearerHeader_AndKeepsTheCookies()
    {
        var token = SessionTokenReaderTests.Mint();
        var context = Routed("ForwardSession", path: "/api/v1/auth/session/refresh");
        context.Request.Headers.Cookie = $"element_session={token}; element_refresh=ele_rt_example";

        var forwarded = await RunAsync(context, new Mock<IDatabase>(MockBehavior.Strict));

        forwarded!.Authorization.ToString().Should().Be($"Bearer {token}");
        // The session endpoints read the refresh cookie themselves.
        forwarded.Cookie.ToString().Should().Contain("element_refresh=ele_rt_example");
        forwarded.ContainsKey("X-User-Id").Should().BeFalse();
        forwarded.ContainsKey("INTERNAL_API_KEY").Should().BeFalse();
    }

    [Fact]
    public async Task IdentityRoute_KeepsABearerTheCallerSent()
    {
        var context = Routed("ForwardSession", path: "/api/v1/api-keys");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}";
        context.Request.Headers.Authorization = "Bearer token-of-a-script";

        var forwarded = await RunAsync(context, new Mock<IDatabase>(MockBehavior.Strict));

        forwarded!.Authorization.ToString().Should().Be("Bearer token-of-a-script");
    }

    [Fact]
    public async Task IdentityRoute_WithoutACookie_IsForwardedAsItCame()
    {
        var context = Routed("ForwardSession", path: "/api/v1/auth/login");

        var forwarded = await RunAsync(context, new Mock<IDatabase>(MockBehavior.Strict));

        forwarded!.ContainsKey("Authorization").Should().BeFalse();
    }

    [Fact]
    public async Task PublicRoute_NeverPassesCookiesOn()
    {
        var context = Routed(marker: null, path: "/api/v1/elements/fe");
        context.Request.Headers.Cookie = $"element_session={SessionTokenReaderTests.Mint()}; element_refresh=ele_rt_example";

        var forwarded = await RunAsync(context, new Mock<IDatabase>(MockBehavior.Strict));

        forwarded.Should().NotBeNull();
        forwarded!.ContainsKey("Cookie").Should().BeFalse();
        forwarded.ContainsKey("Authorization").Should().BeFalse();
        forwarded.ContainsKey("X-User-Id").Should().BeFalse();
    }

    /// <summary>Runs the middleware and returns the headers the backend would have received, or null when it was not reached.</summary>
    private static async Task<IHeaderDictionary?> RunAsync(
        DefaultHttpContext context, Mock<IDatabase> redis, IHttpClientFactory? identity = null)
    {
        IHeaderDictionary? forwarded = null;
        var middleware = new ApiKeyValidationMiddleware(
            ctx => { forwarded = ctx.Request.Headers; return Task.CompletedTask; },
            GatewayHandlerTests.MultiplexerFor(redis),
            identity ?? new Mock<IHttpClientFactory>(MockBehavior.Strict).Object,
            Config,
            Tokens);

        await middleware.InvokeAsync(context);
        return forwarded;
    }

    private static async Task<string?> DetailAsync(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        return problem.RootElement.GetProperty("detail").GetString();
    }

    // A request matched to a YARP route that carries the given marker in its metadata ("true"), or none.
    private static DefaultHttpContext Routed(string? marker, string path = "/api/v1/orders")
    {
        var route = new RouteConfig
        {
            RouteId = "route",
            ClusterId = "cluster",
            Metadata = marker is null ? null : new Dictionary<string, string> { [marker] = "true" },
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
