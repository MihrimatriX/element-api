using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StackExchange.Redis;

namespace Element.Services.IntegrationTests.Infrastructure;

/// <summary>
/// identity-service on the test containers, with the few things a test about concurrency or storage needs
/// besides HTTP: a look into its database, a second connection that holds a lock, and the gateway's Redis.
/// </summary>
public sealed class IdentityApp : IAsyncDisposable
{
    public const string Password = "Password1!";
    public const string DeleteConfirmation = "HESABIMI SİL";
    public const string InternalKey = "test-internal-key";
    public const string RefreshCookie = "element_refresh";
    private const string DefaultDatabase = "element_identity_db";
    private static readonly TimeSpan BlockedTimeout = TimeSpan.FromSeconds(15);

    private readonly WebApplicationFactory<AuthController> _factory;
    private readonly IntegrationTestContainers _containers;
    private readonly string _database;

    public IdentityApp(IntegrationTestContainers containers, Action<IWebHostBuilder>? overrides = null, string database = DefaultDatabase)
    {
        _containers = containers;
        _database = database;
        _factory = new WebApplicationFactory<AuthController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
            builder.UseSetting("RedisConnection", containers.RedisConnection);
            builder.UseSetting("JwtSettings:Secret", "IntegrationTestSecretKey_Minimum32Chars!");
            builder.UseSetting("INTERNAL_API_KEY", InternalKey);
            IntegrationTestSettings.RabbitMqSettings(containers)(builder);
            overrides?.Invoke(builder);
        });
        Client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    /// <summary>A client without a cookie jar: a test sends exactly the credentials it names.</summary>
    public HttpClient Client { get; }

    public IServiceProvider Services => _factory.Services;

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, _database);

    /// <summary>Registers a new account; returns its address and id.</summary>
    public async Task<(string Email, Guid UserId)> RegisterAsync()
    {
        var email = $"identity-{Guid.NewGuid():N}@test.local";
        (await Client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, Password, "Test", "User"))).EnsureSuccessStatusCode();
        return (email, await ScalarAsync<Guid>("SELECT \"Id\" FROM \"AspNetUsers\" WHERE \"Email\" = @p", email));
    }

    public Task<HttpResponseMessage> SignInAsync(string email, string password = Password) =>
        Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));

    /// <summary>Signs in and returns the access token from the body and the refresh token from its cookie.</summary>
    public async Task<(string AccessToken, string RefreshToken)> TokensAsync(string email)
    {
        var login = await SignInAsync(email);
        login.EnsureSuccessStatusCode();
        return ((await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token, RefreshTokenOf(login)!);
    }

    /// <summary>The refresh token an answer sets, or null when it sets none.</summary>
    public static string? RefreshTokenOf(HttpResponseMessage response)
    {
        const string prefix = RefreshCookie + "=ele_rt_";
        return response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.Where(cookie => cookie.StartsWith(prefix, StringComparison.Ordinal))
                .Select(cookie => cookie[(RefreshCookie.Length + 1)..cookie.IndexOf(';')])
                .SingleOrDefault()
            : null;
    }

    public Task<HttpResponseMessage> RefreshAsync(string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/session/refresh");
        request.Headers.Add("Cookie", $"{RefreshCookie}={refreshToken}");
        return Client.SendAsync(request);
    }

    /// <summary>A request with an access token, and a JSON body when there is one.</summary>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return Client.SendAsync(request);
    }

    /// <summary>The session an access token was issued for (its <c>session_id</c> claim).</summary>
    public static Guid SessionIdOf(string accessToken)
    {
        var payload = accessToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var json = Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='));
        return JsonDocument.Parse(json).RootElement.GetProperty("session_id").GetGuid();
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Runs a statement whose only parameter is <c>@p</c> and returns its first value.</summary>
    public async Task<T> ScalarAsync<T>(string sql, object parameter)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("p", parameter);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public static async Task ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Waits until <paramref name="request"/> waits for a database lock another connection holds, or has been
    /// answered without waiting. Either way it has gone as far as it can.
    /// </summary>
    public async Task UntilBlockedOrDoneAsync(Task request)
    {
        var deadline = DateTime.UtcNow + BlockedTimeout;
        while (!request.IsCompleted && DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync<long>(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = @p AND wait_event_type = 'Lock'", _database) > 0)
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    /// <summary>The mark the gateway reads for this session, or null when there is none.</summary>
    public async Task<string?> SessionMarkAsync(Guid sessionId)
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(_containers.RedisConnection);
        return await redis.GetDatabase().StringGetAsync($"session:{sessionId:D}");
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
    }
}

/// <summary>The real password hasher, counting how often a password was compared (by far the slowest step of a sign-in).</summary>
public sealed class CountingHasher : PasswordHasher<ApplicationUser>
{
    private static int _comparisons;

    public static int Comparisons => _comparisons;

    /// <summary>Puts it in place of the hasher of an app under test.</summary>
    public static void Install(IWebHostBuilder builder) => builder.ConfigureTestServices(
        services => services.AddScoped<IPasswordHasher<ApplicationUser>, CountingHasher>());

    public static void StartOver() => _comparisons = 0;

    public override PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
    {
        Interlocked.Increment(ref _comparisons);
        return base.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }
}
