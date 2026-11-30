using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Element.Services.IntegrationTests;

/// <summary>
/// Identity service on real Postgres/Redis: register -> login -> API key -> internal key validation,
/// plus webhook CRUD against the migrated schema (URL validation, per-user cap, internal list auth).
/// </summary>
[Trait("Category", "Integration")]
public class IdentityServiceIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string TestInternalApiKey = "test-internal-key";

    private readonly IntegrationTestContainers _containers;

    public IdentityServiceIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    private WebApplicationFactory<AuthController> CreateFactory() =>
        new WebApplicationFactory<AuthController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection",
                    IntegrationTestSettings.BuildPostgresConnection(_containers, "element_identity_db"));
                builder.UseSetting("RedisConnection", _containers.RedisConnection);
                builder.UseSetting("JwtSettings:Secret", "IntegrationTestSecretKey_Minimum32Chars!");
                builder.UseSetting("INTERNAL_API_KEY", TestInternalApiKey);
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

    [Fact]
    public async Task Register_Login_GenerateKey_ValidateKey_Succeeds()
    {
        await using var app = CreateFactory();
        var client = app.CreateClient();
        var email = $"user-{Guid.NewGuid():N}@test.local";

        var register = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(
            email, "Password1!", "Test", "User"));
        register.EnsureSuccessStatusCode();

        // A second sign-up with the same address is refused as a validation problem that names Identity's error code.
        var duplicate = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(
            email, "Password1!", "Test", "User"));
        var duplicateProblem = await ProblemAssert.IsProblemAsync(duplicate, HttpStatusCode.BadRequest);
        Assert.Contains(
            duplicateProblem.GetProperty("errors").EnumerateObject(),
            error => error.Name is "DuplicateUserName" or "DuplicateEmail");

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Password1!"));
        login.EnsureSuccessStatusCode();
        var auth = await login.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);

        var keyRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/api-keys/generate");
        keyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);
        keyRequest.Content = JsonContent.Create(new GenerateKeyRequest("integration", 50));
        var keyResponse = await client.SendAsync(keyRequest);
        keyResponse.EnsureSuccessStatusCode();

        // Raw keys look like "ele_live_" + 32 characters.
        var keyDocument = await keyResponse.Content.ReadFromJsonAsync<JsonElement>();
        var rawKey = keyDocument.GetProperty("apiKey").GetString();
        Assert.StartsWith("ele_live_", rawKey);
        Assert.Equal(41, rawKey!.Length);

        // The gateway-facing validation endpoint only answers callers with the internal key.
        var validate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/internal/api-keys/validate");
        validate.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", TestInternalApiKey);
        validate.Content = JsonContent.Create(new ValidateKeyRequest(rawKey));
        var validateResponse = await client.SendAsync(validate);
        validateResponse.EnsureSuccessStatusCode();
        var dto = await validateResponse.Content.ReadFromJsonAsync<ApiKeyResponseDto>();
        Assert.NotNull(dto);
        Assert.True(dto!.IsActive);
        Assert.NotEqual(Guid.Empty, dto.UserId);
        Assert.Equal(10, dto.RateLimitTps);

        // Run CRUD against the migrated PostgreSQL schema, not an in-memory model.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        var emptyHooks = await client.GetAsync("/api/v1/webhooks");
        emptyHooks.EnsureSuccessStatusCode();
        Assert.Empty((await emptyHooks.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        var createHook = await client.PostAsJsonAsync("/api/v1/webhooks", new
        {
            url = "https://example.test/element-webhook",
            events = new[] { "price.updated", "order.updated" },
            secret = "integration-webhook-secret"
        });
        createHook.EnsureSuccessStatusCode();
        var hook = await createHook.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(hook.TryGetProperty("secret", out _));
        var hookId = hook.GetProperty("id").GetGuid();
        var hooks = await client.GetFromJsonAsync<JsonElement>("/api/v1/webhooks");
        Assert.Single(hooks.EnumerateArray());
        (await client.DeleteAsync($"/api/v1/webhooks/{hookId}")).EnsureSuccessStatusCode();
        hooks = await client.GetFromJsonAsync<JsonElement>("/api/v1/webhooks");
        Assert.Empty(hooks.EnumerateArray());
        // Delete is a hard delete, so a second delete of the same hook finds nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/v1/webhooks/{hookId}")).StatusCode);

        // Single-label (container-internal) hosts are rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/webhooks",
            new { url = "https://identity-service:8080/api/v1/internal/webhooks", events = new[] { "order.updated" }, secret = "s" })).StatusCode);

        // 11 concurrent creates: the per-user cap of 10 holds, exactly one gets 409.
        var burst = await Task.WhenAll(Enumerable.Range(0, 11).Select(i => client.PostAsJsonAsync("/api/v1/webhooks",
            new { url = $"https://example.test/hook-{i}", events = new[] { "order.updated" }, secret = "s" })));
        Assert.Equal(10, burst.Count(r => r.IsSuccessStatusCode));
        var overTheCap = Assert.Single(burst, r => r.StatusCode == HttpStatusCode.Conflict);
        await ProblemAssert.IsProblemWithLegacyMemberAsync(overTheCap, HttpStatusCode.Conflict, "message");

        // The notification-facing list needs the exact internal key and returns the customer's 10 hooks.
        var internalList = $"/api/v1/internal/webhooks?event=order.updated&customerId={dto.UserId}";
        var wrongKey = new HttpRequestMessage(HttpMethod.Get, internalList);
        wrongKey.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", "test-internal-kez");
        // A bare Unauthorized() has no hand-written body; [ApiController] still answers it as a problem.
        await ProblemAssert.IsProblemAsync(await client.SendAsync(wrongKey), HttpStatusCode.Unauthorized);
        var delivered = await InternalListAsync(client, internalList);
        Assert.Equal(10, delivered.Count);
    }

    [Fact]
    public async Task InternalWebhookList_PagesThroughEveryCustomersSubscriptions_EachOnce()
    {
        await using var app = CreateFactory();
        var client = app.CreateClient();
        var marker = Guid.NewGuid().ToString("N");

        // Two customers with price hooks, and one hook that only wants order updates.
        var expected = new List<string>();
        foreach (var customer in new[] { "a", "b" })
        {
            var token = await RegisterAndLoginAsync(client, $"pager-{customer}-{marker}@test.local");
            for (var i = 0; i < 4; i++)
            {
                var url = $"https://example.test/{marker}/{customer}{i}";
                expected.Add(url);
                await CreateHookAsync(client, token, url, "price.updated", "secret-" + marker);
            }

            await CreateHookAsync(client, token, $"https://example.test/{marker}/{customer}-orders", "order.updated", "secret-" + marker);
        }

        // Walk the whole list three rows at a time, the way notification-service does.
        var seen = new List<JsonElement>();
        Guid? after = null;
        while (true)
        {
            var page = await InternalListAsync(client, $"/api/v1/internal/webhooks?event=price.updated&limit=3&after={after}");
            Assert.InRange(page.Count, 0, 3);
            seen.AddRange(page);
            if (page.Count < 3)
            {
                break;
            }

            after = page[^1].GetProperty("id").GetGuid();
            Assert.True(seen.Count < 10_000, "the pages never end");
        }

        // Every price hook of both customers exactly once (other tests' hooks may sit in between), with what a delivery needs.
        var mine = seen.Where(row => row.GetProperty("url").GetString()!.Contains(marker)).ToList();
        Assert.Equal(expected.Order(), mine.Select(row => row.GetProperty("url").GetString()!).Order());
        Assert.Equal(seen.Count, seen.Select(row => row.GetProperty("id").GetGuid()).Distinct().Count());
        Assert.All(mine, row =>
        {
            Assert.Equal("secret-" + marker, row.GetProperty("secret").GetString());
            Assert.Equal("price.updated", row.GetProperty("events").GetString());
        });

        // The page size has bounds: 0 still returns a row, and a huge one is cut off instead of refused.
        Assert.Single(await InternalListAsync(client, "/api/v1/internal/webhooks?event=price.updated&limit=0"));
        Assert.InRange((await InternalListAsync(client, "/api/v1/internal/webhooks?event=price.updated&limit=100000")).Count, 8, 200);
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client, string email)
    {
        (await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password1!", "Test", "User"))).EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Password1!"));
        login.EnsureSuccessStatusCode();
        return (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token;
    }

    private static async Task CreateHookAsync(HttpClient client, string token, string url, string eventName, string secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks")
        {
            Content = JsonContent.Create(new { url, events = new[] { eventName }, secret }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(request)).EnsureSuccessStatusCode();
    }

    private static async Task<List<JsonElement>> InternalListAsync(HttpClient client, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", TestInternalApiKey);
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }
}
