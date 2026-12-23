using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Gateway.Middleware;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.IntegrationTests;

/// <summary>
/// Gateway + real identity service + Redis: public routes stay anonymous, protected routes need a valid
/// X-API-Key. The gateway asks identity about a key once and remembers the answer in Redis; a key that is
/// revoked, or whose account changes its password or is deleted, is refused on its very next request,
/// and a remembered key keeps working while identity cannot be reached (ADR 0007).
/// </summary>
[Trait("Category", "Integration")]
public class GatewayApiKeyIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    /// <summary>Nothing listens here: proxied calls fail fast, which is fine because only auth is tested.</summary>
    private const string UnreachableCatalogUrl = "http://127.0.0.1:59999";
    /// <summary>A route that needs an API key. The catalogue behind it is not running.</summary>
    private const string ProtectedPath = "/api/v1/elements/Au/history";
    private const string Password = "Password1!";
    private const string InternalKey = "test-internal-key";

    private readonly IntegrationTestContainers _containers;

    public GatewayApiKeyIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task ElementsRoute_AllowsAnonymousGet()
    {
        await using var identity = CreateIdentityFactory();
        var identityBase = identity.CreateClient().BaseAddress!.ToString().TrimEnd('/');

        await using var gateway = CreateGatewayFactory(identityBase);
        var response = await gateway.CreateClient().GetAsync("/api/v1/elements/Au");

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task HistoryRoute_Returns401_WithoutApiKey()
    {
        await using var identity = CreateIdentityFactory();
        var identityBase = identity.CreateClient().BaseAddress!.ToString().TrimEnd('/');

        await using var gateway = CreateGatewayFactory(identityBase);
        var response = await gateway.CreateClient().GetAsync("/api/v1/elements/Au/history");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ElementsRoute_PassesApiKeyValidation_WithValidKey()
    {
        var rawKey = await CreateApiKeyAsync();

        await using var identity = CreateIdentityFactory();
        var identityBase = identity.CreateClient().BaseAddress!.ToString().TrimEnd('/');

        await using var gateway = CreateGatewayFactory(identityBase);
        var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", rawKey);

        var response = await client.GetAsync("/api/v1/elements/Au");

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ValidKey_IsAskedAboutOnce_AndRefusedOnTheNextRequestAfterItIsRevoked()
    {
        await using var identity = CreateIdentityFactory();
        var link = new IdentityLink(identity);
        await using var gateway = CreateGatewayFactory(link);
        var account = await RegisterAsync(identity);
        var key = await IssueKeyAsync(identity, account);
        var otherKey = await IssueKeyAsync(identity, account);

        // The first request asks identity-service, the next ones read the answer from Redis.
        for (var request = 0; request < 3; request++)
        {
            await AssertPassesTheKeyCheckAsync(gateway, key.RawKey);
        }

        Assert.Equal(1, link.Validations);
        await AssertPassesTheKeyCheckAsync(gateway, otherKey.RawKey);
        Assert.Equal(2, link.Validations);

        var revoke = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/api-keys/{key.Id}");
        revoke.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        (await identity.CreateClient().SendAsync(revoke)).EnsureSuccessStatusCode();

        // Refused at once, not when the remembered answer runs out, and without asking identity again.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, key.RawKey)).StatusCode);
        Assert.Equal(2, link.Validations);
        // The account's other key was not revoked and is still remembered.
        await AssertPassesTheKeyCheckAsync(gateway, otherKey.RawKey);
        Assert.Equal(2, link.Validations);
    }

    [Fact]
    public async Task PasswordChange_RefusesEveryKeyOfTheAccountAtOnce_AndNobodyElses()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(new IdentityLink(identity));
        var account = await RegisterAsync(identity);
        var bystander = await RegisterAsync(identity);
        var firstKey = await IssueKeyAsync(identity, account);
        var secondKey = await IssueKeyAsync(identity, account);
        var bystanderKey = await IssueKeyAsync(identity, bystander);
        foreach (var key in new[] { firstKey, secondKey, bystanderKey })
        {
            await AssertPassesTheKeyCheckAsync(gateway, key.RawKey);
        }

        var change = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/password/change")
        {
            Content = JsonContent.Create(new { currentPassword = Password, password = "AnotherPassword2!" }),
        };
        change.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        (await identity.CreateClient().SendAsync(change)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, firstKey.RawKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, secondKey.RawKey)).StatusCode);
        await AssertPassesTheKeyCheckAsync(gateway, bystanderKey.RawKey);
    }

    [Fact]
    public async Task DeletedAccount_ItsKeyIsRefusedAtOnce()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(new IdentityLink(identity));
        var account = await RegisterAsync(identity);
        var key = await IssueKeyAsync(identity, account);
        await AssertPassesTheKeyCheckAsync(gateway, key.RawKey);

        var delete = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/delete")
        {
            Content = JsonContent.Create(new { password = Password, confirmation = "HESABIMI SİL" }),
        };
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        (await identity.CreateClient().SendAsync(delete)).EnsureSuccessStatusCode();

        // ADR 0006 counts on this: a deleted account cannot start anything new through a key the gateway remembers.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, key.RawKey)).StatusCode);
    }

    [Fact]
    public async Task RememberedKey_KeepsWorkingWhileIdentityIsDown_AndAKeyNotSeenBeforeGets503()
    {
        await using var identity = CreateIdentityFactory();
        var link = new IdentityLink(identity);
        await using var gateway = CreateGatewayFactory(link);
        var account = await RegisterAsync(identity);
        var rememberedKey = await IssueKeyAsync(identity, account);
        var unseenKey = await IssueKeyAsync(identity, account);
        await AssertPassesTheKeyCheckAsync(gateway, rememberedKey.RawKey);

        link.Down = true;

        await AssertPassesTheKeyCheckAsync(gateway, rememberedKey.RawKey);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(gateway, unseenKey.RawKey)).StatusCode);
    }

    [Fact]
    public async Task UnknownKey_Is401EveryTime_AndIsNotRemembered()
    {
        await using var identity = CreateIdentityFactory();
        var link = new IdentityLink(identity);
        await using var gateway = CreateGatewayFactory(link);
        var unknownKey = "ele_live_" + Guid.NewGuid().ToString("N");

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, unknownKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(gateway, unknownKey)).StatusCode);

        Assert.Equal(2, link.Validations);
    }

    /// <summary>Two services with different internal keys are our mistake; the customer's key may be fine.</summary>
    [Fact]
    public async Task GatewayWithTheWrongInternalKey_Answers503_NotThatTheCustomersKeyIsBad()
    {
        await using var identity = CreateIdentityFactory();
        var link = new IdentityLink(identity);
        await using var gateway = CreateGatewayFactory(link)
            .WithWebHostBuilder(builder => builder.UseSetting("INTERNAL_API_KEY", "not-the-key-of-identity"));
        var key = await IssueKeyAsync(identity, await RegisterAsync(identity));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(gateway, key.RawKey)).StatusCode);

        Assert.Equal(1, link.Validations);
        Assert.Equal(HttpStatusCode.Forbidden, link.LastAnswer);
    }

    /// <summary>
    /// The key was accepted when the request got as far as the catalogue, which is not running: the proxy
    /// answers 502. 401, 400, 429 and 503 are the gateway's own answers from the key check.
    /// </summary>
    private static async Task AssertPassesTheKeyCheckAsync(WebApplicationFactory<ApiKeyValidationMiddleware> gateway, string rawKey)
    {
        var response = await SendAsync(gateway, rawKey);
        Assert.True(response.StatusCode == HttpStatusCode.BadGateway,
            $"Expected the key to be accepted (502 from the unreachable catalogue), got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static Task<HttpResponseMessage> SendAsync(WebApplicationFactory<ApiKeyValidationMiddleware> gateway, string rawKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ProtectedPath);
        request.Headers.Add("X-API-Key", rawKey);
        return gateway.CreateClient().SendAsync(request);
    }

    /// <summary>Registers an account and signs it in.</summary>
    private static async Task<(string Email, string Token)> RegisterAsync(WebApplicationFactory<AuthController> identity)
    {
        var client = identity.CreateClient();
        var email = $"gw-{Guid.NewGuid():N}@test.local";
        (await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, Password, "Gw", "User"))).EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        login.EnsureSuccessStatusCode();
        return (email, (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token);
    }

    /// <summary>Issues an API key for the account; returns the raw key and its id.</summary>
    private static async Task<(string RawKey, Guid Id)> IssueKeyAsync(
        WebApplicationFactory<AuthController> identity, (string Email, string Token) account)
    {
        var keyRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/api-keys/generate");
        keyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        keyRequest.Content = JsonContent.Create(new GenerateKeyRequest("gateway-e2e", 10));
        var keyResponse = await identity.CreateClient().SendAsync(keyRequest);
        keyResponse.EnsureSuccessStatusCode();
        var keyDocument = await keyResponse.Content.ReadFromJsonAsync<JsonElement>();
        return (keyDocument.GetProperty("apiKey").GetString()!, keyDocument.GetProperty("details").GetProperty("id").GetGuid());
    }

    /// <summary>Registers a user, logs in and returns a freshly generated raw API key.</summary>
    private async Task<string> CreateApiKeyAsync()
    {
        await using var identity = CreateIdentityFactory();
        return (await IssueKeyAsync(identity, await RegisterAsync(identity))).RawKey;
    }

    private WebApplicationFactory<AuthController> CreateIdentityFactory() =>
        new WebApplicationFactory<AuthController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection",
                    IntegrationTestSettings.BuildPostgresConnection(_containers, "element_identity_gw"));
                // The same Redis as the gateway: identity-service marks revoked keys there.
                builder.UseSetting("RedisConnection", _containers.RedisConnection);
                builder.UseSetting("JwtSettings:Secret", "IntegrationTestSecretKey_Minimum32Chars!");
                builder.UseSetting("INTERNAL_API_KEY", InternalKey);
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

    /// <summary>The gateway on the Redis container, with no route to identity-service: only public routes work.</summary>
    private WebApplicationFactory<ApiKeyValidationMiddleware> CreateGatewayFactory(string identityBase) =>
        new WebApplicationFactory<ApiKeyValidationMiddleware>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("RedisConnection", _containers.RedisConnection);
                builder.UseSetting("IdentityServiceInternalUrl", identityBase);
                builder.UseSetting("INTERNAL_API_KEY", InternalKey);
                builder.UseSetting("ElementServiceInternalUrl", UnreachableCatalogUrl);
                builder.UseSetting("ReverseProxy:Clusters:element-cluster:Destinations:destination1:Address", UnreachableCatalogUrl);
            });

    /// <summary>The gateway on the Redis container, asking the identity-service of this test about API keys.</summary>
    private WebApplicationFactory<ApiKeyValidationMiddleware> CreateGatewayFactory(IdentityLink link) =>
        CreateGatewayFactory("http://identity-service.test").WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(link)));

    /// <summary>
    /// The gateway's connection to identity-service: hands out clients of the in-memory test server, counts the
    /// key validations that go through, and can be cut to play an identity outage.
    /// </summary>
    private sealed class IdentityLink(WebApplicationFactory<AuthController> identity) : IHttpClientFactory
    {
        private int _validations;

        /// <summary>While true every call fails the way an unreachable service does.</summary>
        public bool Down { get; set; }

        /// <summary>How many times the gateway asked identity-service about a key.</summary>
        public int Validations => _validations;

        /// <summary>The status identity-service answered last.</summary>
        public HttpStatusCode? LastAnswer { get; private set; }

        public HttpClient CreateClient(string name) => new(new Handler(this, identity.Server.CreateHandler()));

        private sealed class Handler(IdentityLink link, HttpMessageHandler testServer) : DelegatingHandler(testServer)
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (link.Down)
                {
                    throw new HttpRequestException("identity-service is down");
                }

                if (request.RequestUri!.AbsolutePath.EndsWith("/internal/api-keys/validate", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref link._validations);
                }

                var response = await base.SendAsync(request, cancellationToken);
                link.LastAnswer = response.StatusCode;
                return response;
            }
        }
    }
}
