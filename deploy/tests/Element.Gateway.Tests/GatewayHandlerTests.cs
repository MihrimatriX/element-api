using System.Net;
using System.Text;
using System.Text.Json;
using Element.Gateway.Middleware.ApiKeyValidation;
using Element.Shared.ApiKeys;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Moq;
using Moq.Protected;
using StackExchange.Redis;

namespace Element.Gateway.Tests;

/// <summary>
/// Covers the identity lookup, the remembered answer in Redis and the Redis per-key rate limit of
/// <see cref="ApiKeyValidator"/>.
/// </summary>
public class GatewayHandlerTests
{
    internal const string ValidKey = "ele_live_12345678901234567890123456789012";
    private static readonly IConfiguration EmptyConfig = new ConfigurationBuilder().Build();

    /// <summary>Fake identity-service that answers every validate call with the given status and body.</summary>
    internal static IHttpClientFactory IdentityFactory(HttpStatusCode status, string responseJson)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(status)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler.Object));
        return factory.Object;
    }

    internal static IHttpClientFactory IdentityFactory(Guid userId, HttpStatusCode status = HttpStatusCode.OK)
    {
        var responseJson = JsonSerializer.Serialize(new { userId, isActive = status == HttpStatusCode.OK, rateLimitTps = 10 });
        return IdentityFactory(status, responseJson);
    }

    internal static IConnectionMultiplexer MultiplexerFor(Mock<IDatabase> redisDb)
    {
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(redisDb.Object);
        return multiplexer.Object;
    }

    /// <summary>Redis whose per-second counter returns <paramref name="requestCount"/> on increment.</summary>
    internal static Mock<IDatabase> RedisWithCounter(long requestCount)
    {
        var redisDb = new Mock<IDatabase>();
        redisDb.Setup(r => r.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(requestCount);
        redisDb.Setup(r => r.KeyExpireAsync(It.IsAny<RedisKey>(), It.IsAny<TimeSpan>(), It.IsAny<ExpireWhen>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
        return redisDb;
    }

    /// <summary>Redis that already holds <paramref name="stored"/> for every API key, and counts like <see cref="RedisWithCounter"/>.</summary>
    internal static Mock<IDatabase> RedisRemembering(string stored, long requestCount = 1)
    {
        var redisDb = RedisWithCounter(requestCount);
        redisDb.Setup(r => r.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync((RedisValue)stored);
        return redisDb;
    }

    private static string HashOf(string rawKey) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(rawKey))).ToLowerInvariant();

    /// <summary>Fake identity-service that confirms every key for one user and counts how often it was asked.</summary>
    private sealed class CountingIdentity
    {
        private readonly CountingHandler _handler;

        public CountingIdentity(Guid userId)
        {
            _handler = new CountingHandler(JsonSerializer.Serialize(new { userId, isActive = true, rateLimitTps = 10 }));
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));
            Factory = factory.Object;
        }

        public IHttpClientFactory Factory { get; }

        public int Calls => _handler.Calls;

        private sealed class CountingHandler(string responseJson) : HttpMessageHandler
        {
            private int _calls;

            public int Calls => _calls;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
                });
            }
        }
    }

    [Fact]
    public async Task ValidateApiKeyAsync_Returns503_WhenIdentityUnreachable()
    {
        var unreachableIdentity = new Mock<IHttpClientFactory>();
        unreachableIdentity.Setup(f => f.CreateClient(It.IsAny<string>())).Throws(new HttpRequestException("down"));

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(new Mock<IDatabase>()), unreachableIdentity.Object, EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_SetsUser_WhenIdentityValidates()
    {
        var userId = Guid.NewGuid();
        var responseJson = JsonSerializer.Serialize(new
        {
            id = userId,
            userId,
            isActive = true,
            rateLimitTps = 20,
        });

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(RedisWithCounter(1)), IdentityFactory(HttpStatusCode.OK, responseJson), EmptyConfig);

        ok.Should().BeTrue();
        vc.IsActive.Should().BeTrue();
        vc.UserId.Should().Be(userId);
        vc.RateLimitTps.Should().Be(20);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_UsesTheRememberedOwner_WithoutAskingIdentity()
    {
        var userId = Guid.NewGuid();
        var redisDb = RedisRemembering(ApiKeyCacheEntry.Active(userId, 7), requestCount: 3);
        var identity = new CountingIdentity(Guid.NewGuid());

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(redisDb), identity.Factory, EmptyConfig);

        ok.Should().BeTrue();
        vc.IsActive.Should().BeTrue();
        vc.UserId.Should().Be(userId);
        identity.Calls.Should().Be(0);
        // The per-second limit is still counted on every request, with the remembered limit.
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("7");
        context.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("4");
    }

    [Fact]
    public async Task ValidateApiKeyAsync_KeepsWorkingOnTheRememberedOwner_WhileIdentityIsDown()
    {
        var userId = Guid.NewGuid();
        var unreachableIdentity = new Mock<IHttpClientFactory>();
        unreachableIdentity.Setup(f => f.CreateClient(It.IsAny<string>())).Throws(new HttpRequestException("down"));

        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            new DefaultHttpContext(), ValidKey, MultiplexerFor(RedisRemembering(ApiKeyCacheEntry.Active(userId, 10))),
            unreachableIdentity.Object, EmptyConfig);

        ok.Should().BeTrue();
        vc.UserId.Should().Be(userId);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_Returns401_ForAKeyMarkedRevoked_WithoutAskingIdentity()
    {
        // identity-service wrote the mark when the key was revoked; even an identity that still said
        // "active" (it cannot, the mark is written after its commit) would not be asked.
        var identity = new CountingIdentity(Guid.NewGuid());
        var redisDb = RedisRemembering(ApiKeyCacheEntry.Revoked);

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(redisDb), identity.Factory, EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        identity.Calls.Should().Be(0);
        redisDb.Verify(r => r.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_RemembersAConfirmedKey_OnlyWhereNothingIsStored()
    {
        var userId = Guid.NewGuid();
        var redisDb = RedisWithCounter(1);
        var identity = new CountingIdentity(userId);

        var (ok, _) = await ApiKeyValidator.ValidateApiKeyAsync(
            new DefaultHttpContext(), ValidKey, MultiplexerFor(redisDb), identity.Factory, EmptyConfig);

        ok.Should().BeTrue();
        identity.Calls.Should().Be(1);
        // When.NotExists: a revoked mark written while identity was being asked must not be overwritten.
        var written = redisDb.Invocations.Single(call => call.Method.Name == nameof(IDatabase.StringSetAsync));
        written.Arguments[0].ToString().Should().Be(ApiKeyCacheEntry.RedisKey(HashOf(ValidKey)));
        written.Arguments[1].ToString().Should().Be(ApiKeyCacheEntry.Active(userId, 10));
        written.Arguments[2].Should().Be(TimeSpan.FromSeconds(30));
        written.Arguments[3].Should().Be(When.NotExists);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_DoesNotRememberAKey_ThatIdentityRejects()
    {
        var redisDb = RedisWithCounter(1);

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(redisDb), IdentityFactory(Guid.NewGuid(), HttpStatusCode.Unauthorized), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(401);
        context.Items["HashedApiKey"].Should().NotBeNull();
        redisDb.Invocations.Should().NotContain(call => call.Method.Name == nameof(IDatabase.StringSetAsync));
    }

    [Theory]
    [InlineData("{\"UserId\":\"3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11\",\"IsActive\":true,\"RateLimitTps\":15}")]
    [InlineData("active:not-a-guid:10")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:0")]
    [InlineData("active:00000000-0000-0000-0000-000000000000:10")]
    public async Task ValidateApiKeyAsync_AsksIdentity_WhenTheStoredValueIsNotOneItWrote(string stored)
    {
        // Whatever else sits under the key (an entry of an older format, a damaged value) proves nothing.
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            new DefaultHttpContext(), ValidKey, MultiplexerFor(RedisRemembering(stored)),
            IdentityFactory(Guid.NewGuid(), HttpStatusCode.Unauthorized), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(401);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_AsksIdentity_WhenRedisCannotBeRead_AndStillSucceedsWhenItCannotBeWritten()
    {
        var userId = Guid.NewGuid();
        var redisDb = RedisWithCounter(1);
        redisDb.Setup(r => r.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.SocketFailure, "read failed"));
        redisDb.Setup(r => r.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<When>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.SocketFailure, "write failed"));
        var identity = new CountingIdentity(userId);

        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            new DefaultHttpContext(), ValidKey, MultiplexerFor(redisDb), identity.Factory, EmptyConfig);

        ok.Should().BeTrue();
        vc.UserId.Should().Be(userId);
        identity.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_Returns429_WhenOverLimit()
    {
        var userId = Guid.NewGuid();

        // Identity allows 10 requests per second; this is the 11th.
        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(RedisWithCounter(11)), IdentityFactory(userId), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Headers["Retry-After"].ToString().Should().Be("1");
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("10");
        context.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("0");
    }

    [Fact]
    public async Task ValidateApiKeyAsync_ReportsRemainingQuota_WhenWithinLimit()
    {
        var context = new DefaultHttpContext();
        var (ok, _) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(RedisWithCounter(3)), IdentityFactory(Guid.NewGuid()), EmptyConfig);

        ok.Should().BeTrue();
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("10");
        context.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("7");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ValidateApiKeyAsync_Returns503_WhenIdentityAnswers5xx(HttpStatusCode identityStatus)
    {
        // An identity outage must neither let the call through nor be reported as a bad key.
        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(RedisWithCounter(1)), IdentityFactory(identityStatus, "{}"), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_Returns401_WhenIdentityAnswersInactive()
    {
        var responseJson = JsonSerializer.Serialize(new { userId = Guid.NewGuid(), isActive = false, rateLimitTps = 10 });

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(RedisWithCounter(1)), IdentityFactory(HttpStatusCode.OK, responseJson), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_Returns429_WhenRedisRateLimitThrows()
    {
        var userId = Guid.NewGuid();
        var redisDb = new Mock<IDatabase>();
        redisDb.Setup(r => r.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));

        var context = new DefaultHttpContext();
        var (ok, vc) = await ApiKeyValidator.ValidateApiKeyAsync(
            context, ValidKey, MultiplexerFor(redisDb), IdentityFactory(userId), EmptyConfig);

        ok.Should().BeFalse();
        vc.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }
}
