using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.DTOs;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.IntegrationTests;

/// <summary>
/// What an answer, a log line or a stored row of identity-service must not give away, what an account cannot do
/// to another one, which tokens count, and the marks the gateway needs even when Redis was away at the moment a
/// session ended.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IdentitySecurityIntegrationTests(IntegrationTestContainers containers) : IClassFixture<IntegrationTestContainers>
{
    private static string UnknownAddress => $"nobody-{Guid.NewGuid():N}@test.local";

    [Fact]
    public async Task SignIn_AnswersAnUnknownAddressLikeAWrongPassword_AndDoesTheSameWork()
    {
        await using var app = new IdentityApp(containers, CountingHasher.Install);
        var (email, _) = await app.RegisterAsync();

        CountingHasher.StartOver();
        var wrongPassword = await app.SignInAsync(email, "not-the-password");
        var forAKnownAddress = CountingHasher.Comparisons;
        CountingHasher.StartOver();
        var unknownAddress = await app.SignInAsync(UnknownAddress, "not-the-password");

        Assert.Equal(HttpStatusCode.Unauthorized, unknownAddress.StatusCode);
        Assert.Equal(await BodyWithoutTraceAsync(wrongPassword), await BodyWithoutTraceAsync(unknownAddress));
        // Comparing a password is by far the slowest step of a sign-in: leaving it out can be timed from outside.
        Assert.Equal(1, forAKnownAddress);
        Assert.Equal(forAKnownAddress, CountingHasher.Comparisons);
    }

    [Fact]
    public async Task PasswordReset_WithABadLink_AnswersAnUnknownAddressLikeAKnownOne()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();

        var known = await app.Client.PostAsJsonAsync("/api/v1/auth/password/reset", new { email, token = "made-up", password = "AnotherPassword2!" });
        var unknown = await app.Client.PostAsJsonAsync("/api/v1/auth/password/reset", new { email = UnknownAddress, token = "made-up", password = "AnotherPassword2!" });

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(await BodyWithoutTraceAsync(known), await BodyWithoutTraceAsync(unknown));
    }

    [Fact]
    public async Task SomeoneElsesKey_CannotBeRevoked_AndIsAnsweredLikeOneThatDoesNotExist()
    {
        await using var app = new IdentityApp(containers);
        var (owner, _) = await app.RegisterAsync();
        var (ownersToken, _) = await app.TokensAsync(owner);
        var issued = await (await app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", ownersToken, new GenerateKeyRequest("mine")))
            .Content.ReadFromJsonAsync<JsonElement>();
        var keyPath = $"/api/v1/api-keys/{issued.GetProperty("details").GetProperty("id").GetGuid()}";
        var (stranger, _) = await app.RegisterAsync();
        var (strangersToken, _) = await app.TokensAsync(stranger);

        var refused = await app.SendAsync(HttpMethod.Delete, keyPath, strangersToken);
        var unknown = await app.SendAsync(HttpMethod.Delete, $"/api/v1/api-keys/{Guid.NewGuid()}", strangersToken);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(await BodyWithoutTraceAsync(unknown), await BodyWithoutTraceAsync(refused));
        Assert.Equal(HttpStatusCode.OK, (await ValidateKeyAsync(app, issued.GetProperty("apiKey").GetString()!)).StatusCode);
        // Its owner can, so it was the owner that made the difference and not the address.
        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Delete, keyPath, ownersToken)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await ValidateKeyAsync(app, issued.GetProperty("apiKey").GetString()!)).StatusCode);
    }

    [Fact]
    public async Task SomeoneElsesWebhook_CannotBeDeleted_AndIsAnsweredLikeOneThatDoesNotExist()
    {
        await using var app = new IdentityApp(containers);
        var (owner, ownerId) = await app.RegisterAsync();
        var (ownersToken, _) = await app.TokensAsync(owner);
        await RegisterHookAsync(app, ownersToken);
        var hookPath = $"/api/v1/webhooks/{await app.ScalarAsync<Guid>("SELECT \"Id\" FROM \"WebhookSubscriptions\" WHERE \"UserId\" = @p", ownerId)}";
        var (stranger, _) = await app.RegisterAsync();
        var (strangersToken, _) = await app.TokensAsync(stranger);

        var refused = await app.SendAsync(HttpMethod.Delete, hookPath, strangersToken);
        var unknown = await app.SendAsync(HttpMethod.Delete, $"/api/v1/webhooks/{Guid.NewGuid()}", strangersToken);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(await BodyWithoutTraceAsync(unknown), await BodyWithoutTraceAsync(refused));
        Assert.Equal(1L, await HooksOfAsync(app, ownerId));
        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Delete, hookPath, ownersToken)).StatusCode);
        Assert.Equal(0L, await HooksOfAsync(app, ownerId));
    }

    [Fact]
    public async Task AccessTokenThatNamesTheSessionOfAnotherAccount_IsRefused()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        var (someoneElse, _) = await app.RegisterAsync();
        var (theirToken, _) = await app.TokensAsync(someoneElse);
        // Signed by this service and naming an open session: only the pair does not belong together.
        await using var scope = app.Services.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<IAccounts>().FindByEmailAsync(email);
        var tokens = scope.ServiceProvider.GetRequiredService<IAccessTokens>();
        var mixed = tokens.Issue(account!, IdentityApp.SessionIdOf(theirToken));
        var matching = tokens.Issue(account!, IdentityApp.SessionIdOf(accessToken));

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(HttpMethod.Get, "/api/v1/auth/profile", mixed)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Get, "/api/v1/auth/profile", matching)).StatusCode);
    }

    /// <summary>
    /// The same claims under the same secret, signed with each HMAC there is. The secret is long enough for all of
    /// them; with a shorter one the longer algorithms would be refused for their key and hide a missing list.
    /// </summary>
    [Theory]
    [InlineData("HS256", HttpStatusCode.OK)]
    [InlineData("HS384", HttpStatusCode.Unauthorized)]
    [InlineData("HS512", HttpStatusCode.Unauthorized)]
    public async Task AccessToken_CountsOnlyWithTheAlgorithmThisServiceSignsWith(string algorithm, HttpStatusCode expected)
    {
        const string secret = "a-signing-secret-for-tests-that-is-longer-than-the-sixty-four-bytes-HS512-asks-for";
        await using var app = new IdentityApp(containers, builder => builder.UseSetting("JwtSettings:Secret", secret));
        var (email, _) = await app.RegisterAsync();
        var (issued, _) = await app.TokensAsync(email);

        var header = Base64Url(Encoding.UTF8.GetBytes($$"""{"alg":"{{algorithm}}","typ":"JWT"}"""));
        var signed = Encoding.ASCII.GetBytes($"{header}.{issued.Split('.')[1]}");
        var key = Encoding.UTF8.GetBytes(secret);
        var signature = algorithm switch
        {
            "HS256" => HMACSHA256.HashData(key, signed),
            "HS384" => HMACSHA384.HashData(key, signed),
            _ => HMACSHA512.HashData(key, signed),
        };
        var token = $"{Encoding.ASCII.GetString(signed)}.{Base64Url(signature)}";

        Assert.Equal(expected, (await app.SendAsync(HttpMethod.Get, "/api/v1/auth/profile", token)).StatusCode);
    }

    /// <summary>A webhook goes on sending the account's orders to whoever registered it, also with a stolen session.</summary>
    [Theory]
    [InlineData("change")]
    [InlineData("reset")]
    public async Task NewPassword_RemovesTheWebhooksOfTheAccount_AndNobodyElses(string how)
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        await RegisterHookAsync(app, accessToken);
        var (other, otherId) = await app.RegisterAsync();
        await RegisterHookAsync(app, (await app.TokensAsync(other)).AccessToken);

        if (how == "change")
        {
            (await app.SendAsync(HttpMethod.Post, "/api/v1/auth/password/change", accessToken,
                new { currentPassword = IdentityApp.Password, password = "AnotherPassword2!" })).EnsureSuccessStatusCode();
        }
        else
        {
            await using var scope = app.Services.CreateAsyncScope();
            var token = await scope.ServiceProvider.GetRequiredService<IAccountPasswords>().NewResetTokenAsync(userId);
            (await app.Client.PostAsJsonAsync("/api/v1/auth/password/reset", new { email, token, password = "AnotherPassword2!" })).EnsureSuccessStatusCode();
        }

        Assert.Equal(0L, await HooksOfAsync(app, userId));
        Assert.Equal(1L, await HooksOfAsync(app, otherId));
    }

    [Fact]
    public async Task NewApiKey_IsAnsweredWithNoStore_BecauseTheRawKeyIsInTheBody()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);

        var issued = await app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", accessToken, new GenerateKeyRequest("script"));

        issued.EnsureSuccessStatusCode();
        Assert.True(issued.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("order.updated")]
    [InlineData("ORDER.UPDATED")]
    [InlineData(" order.updated ")]
    [InlineData("order")]
    public async Task OrderHooks_AreNeverListedForAnotherCustomer_HoweverTheEventIsSpelled(string eventName)
    {
        await using var app = new IdentityApp(containers);
        var (email, owner) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        (await app.SendAsync(HttpMethod.Post, "/api/v1/webhooks", accessToken,
            new { url = "https://example.test/hook", events = new[] { "order.updated" }, secret = "s" })).EnsureSuccessStatusCode();

        var forNobody = await InternalHooksAsync(app, $"?event={Uri.EscapeDataString(eventName)}");
        var forSomeoneElse = await InternalHooksAsync(app, $"?event={Uri.EscapeDataString(eventName)}&customerId={Guid.NewGuid()}");

        Assert.Empty(forNobody);
        Assert.Empty(forSomeoneElse);
        if (eventName.Trim().Contains('.'))
        {
            Assert.Single(await InternalHooksAsync(app, $"?event={Uri.EscapeDataString(eventName)}&customerId={owner}"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("test-internal-ke")]
    [InlineData("test-internal-key-and-more")]
    [InlineData("TEST-INTERNAL-KEY")]
    public async Task InternalEndpoints_Answer403_WithoutTheExactKey_WhateverElseTheRequestSays(string? key)
    {
        await using var app = new IdentityApp(containers);
        foreach (var request in new[]
                 {
                     new HttpRequestMessage(HttpMethod.Get, "/api/v1/internal/webhooks"),
                     new HttpRequestMessage(HttpMethod.Get, "/api/v1/internal/webhooks?limit=many"),
                     new HttpRequestMessage(HttpMethod.Post, "/api/v1/internal/api-keys/validate") { Content = JsonContent.Create(new ValidateKeyRequest("ele_live_x")) },
                     new HttpRequestMessage(HttpMethod.Post, "/api/v1/internal/api-keys/validate") { Content = JsonContent.Create("no key at all") },
                 })
        {
            if (key is not null)
            {
                request.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", key);
            }

            var problem = await ProblemAssert.IsProblemAsync(await app.Client.SendAsync(request), HttpStatusCode.Forbidden);
            Assert.Equal("INTERNAL_API_KEY required.", problem.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task InternalEndpoints_AreClosedToEverybody_WhileNoKeyIsConfigured()
    {
        await using var app = new IdentityApp(containers, builder => builder.UseSetting("INTERNAL_API_KEY", ""));
        foreach (var key in new[] { null, "", IdentityApp.InternalKey })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/internal/webhooks");
            if (key is not null)
            {
                request.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", key);
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.SendAsync(request)).StatusCode);
        }
    }

    /// <summary>The gateway tells its own mistake (403) from a customer's bad key (401) by the status.</summary>
    [Fact]
    public async Task KeyThatIsNobodys_Is401_ToACallerWithTheInternalKey()
    {
        await using var app = new IdentityApp(containers);

        var problem = await ProblemAssert.IsProblemAsync(
            await ValidateKeyAsync(app, "ele_live_" + Guid.NewGuid().ToString("N")), HttpStatusCode.Unauthorized);

        Assert.Equal("Invalid or inactive API Key.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task SessionThatEndedWhileRedisWasAway_IsMarkedAsSoonAsAServiceReachesRedis()
    {
        Guid sessionId;
        // Port 1: nothing listens there. Signing out works, but the gateway hears nothing of it.
        await using (var app = new IdentityApp(containers, builder => builder.UseSetting("RedisConnection", "127.0.0.1:1")))
        {
            var (email, _) = await app.RegisterAsync();
            var (accessToken, _) = await app.TokensAsync(email);
            sessionId = IdentityApp.SessionIdOf(accessToken);
            Assert.Equal(HttpStatusCode.NoContent, (await app.SendAsync(HttpMethod.Post, "/api/v1/auth/session/logout", accessToken)).StatusCode);
            Assert.Null(await app.SessionMarkAsync(sessionId));
        }

        // The process is gone as well. The next one finds that the mark is still owed.
        await using var restarted = new IdentityApp(containers, builder => builder.UseSetting("Session:EndedMarkRetryEvery", "00:00:01"));
        await BrokerSpy.UntilAsync(async () => await restarted.SessionMarkAsync(sessionId) == "ended",
            TimeSpan.FromSeconds(30), "the mark of a session that ended while Redis was away");
    }

    /// <summary>
    /// Production logs from Information up; this listens from Debug, one level lower. (MVC writes the arguments
    /// of every action at Trace, which no configuration of this service turns on.)
    /// </summary>
    [Fact]
    public async Task NoLogLineHoldsAPassword_AToken_AKeyOrASigningSecret()
    {
        var log = new RecordingLoggerProvider();
        await using var app = new IdentityApp(containers, builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ILoggerFactory>(LoggerFactory.Create(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(log)))));
        var (email, _) = await app.RegisterAsync();
        await app.SignInAsync(email, "wrong-guess-of-a-password");
        var (accessToken, refreshToken) = await app.TokensAsync(email);
        var key = await app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", accessToken, new GenerateKeyRequest("logged"));
        var rawKey = (await key.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("apiKey").GetString()!;
        (await ValidateKeyAsync(app, rawKey)).EnsureSuccessStatusCode();
        (await app.SendAsync(HttpMethod.Post, "/api/v1/webhooks", accessToken,
            new { url = "https://example.test/hook", events = new[] { "price.updated" }, secret = "a-signing-secret" })).EnsureSuccessStatusCode();
        var renewed = IdentityApp.RefreshTokenOf(await app.RefreshAsync(refreshToken))!;
        (await app.SendAsync(HttpMethod.Post, "/api/v1/auth/password/change", accessToken,
            new { currentPassword = IdentityApp.Password, password = "AnotherPassword2!" })).EnsureSuccessStatusCode();

        Assert.NotEmpty(log.Lines);
        string[] secrets = [IdentityApp.Password, "wrong-guess-of-a-password", "AnotherPassword2!", accessToken, refreshToken, renewed, rawKey, "a-signing-secret", IdentityApp.InternalKey];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(log.Lines, line => line.Contains(secret, StringComparison.Ordinal));
        }
    }

    private static Task<HttpResponseMessage> ValidateKeyAsync(IdentityApp app, string rawKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/internal/api-keys/validate") { Content = JsonContent.Create(new ValidateKeyRequest(rawKey)) };
        request.Headers.Add("INTERNAL_API_KEY", IdentityApp.InternalKey);
        return app.Client.SendAsync(request);
    }

    private static async Task RegisterHookAsync(IdentityApp app, string accessToken) =>
        (await app.SendAsync(HttpMethod.Post, "/api/v1/webhooks", accessToken,
            new { url = "https://example.test/hook", events = new[] { "order.updated" }, secret = "s" })).EnsureSuccessStatusCode();

    private static Task<long> HooksOfAsync(IdentityApp app, Guid userId) =>
        app.ScalarAsync<long>("SELECT count(*) FROM \"WebhookSubscriptions\" WHERE \"UserId\" = @p", userId);

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    private static async Task<List<JsonElement>> InternalHooksAsync(IdentityApp app, string query)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/internal/webhooks" + query);
        request.Headers.Add("INTERNAL_API_KEY", IdentityApp.InternalKey);
        var response = await app.Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }

    /// <summary>Everything in a problem body except the id of the request.</summary>
    private static async Task<string> BodyWithoutTraceAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>();
        body!.Remove("traceId");
        return $"{(int)response.StatusCode} {JsonSerializer.Serialize(body)}";
    }

    /// <summary>Keeps every line any logger of the host writes, whatever its level.</summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Lines.Enqueue(state.ToString() ?? "");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
