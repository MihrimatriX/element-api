using Element.Gateway;
using Element.Gateway.Middleware;
using Element.Gateway.Middleware.Sessions;
using Element.Shared.Extensions;
using Element.Shared.Middleware;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using StackExchange.Redis;

// CORS policy names. "PublicScience" is also referenced by the v2 routes in appsettings.json.
const string PublicScienceCorsPolicy = "PublicScience";
const string ElementCorsPolicy = "ElementCors";
const string DefaultRedisConnection = "localhost:6379";
const long MaxRequestBodyBytes = 1_048_576; // 1 MB

var builder = WebApplication.CreateBuilder(args);

// Same 1MB cap as Caddy, so it also holds when the gateway port is reached directly (base compose).
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
    options.AddServerHeader = false;
});

builder.AddConsoleLogging("Element.Gateway");

// Used by ApiKeyValidator to ask identity-service whether an API key is valid.
builder.Services.AddHttpClient();

var redisConnection = builder.Configuration.GetValue<string>("RedisConnection") ?? DefaultRedisConnection;
var redisOptions = ConfigurationOptions.Parse(redisConnection);
redisOptions.AbortOnConnectFail = false;
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisOptions));

// The web session's access token is checked here, with the secret identity-service signs it with (ADR 0009).
// Without it every signed-in page would answer 401, so a gateway that lacks it does not start.
if (string.IsNullOrWhiteSpace(builder.Configuration["JwtSettings:Secret"]))
{
    throw new InvalidOperationException(
        "JWT Secret not configured. Give the gateway the same JwtSettings:Secret as identity-service.");
}

builder.Services.AddSingleton<SessionTokenReader>();

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Services.AddHealthChecks()
    // Timeout keeps /health answering (Degraded) inside the compose curl timeout (5s) when Redis is slow/unreachable.
    .AddRedis(redisConnection, name: "Redis", failureStatus: HealthStatus.Degraded, timeout: TimeSpan.FromSeconds(3));

// Per-IP edge quotas; the numbers live in RateLimitPolicy (register / auth / public, and open live streams).
builder.Services.AddRateLimiter(options =>
{
    options.GlobalLimiter = RateLimitPolicy.CreateLimiter();
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = RateLimitPolicy.WriteRejectionAsync;
});

var corsOrigins = ResolveCorsOrigins(builder.Configuration);
// The same list answers two questions: which pages may read answers (CORS), and which pages may send a
// request that changes something (CrossOriginGuardMiddleware).
builder.Services.AddSingleton(new TrustedOrigins(corsOrigins));
builder.Services.AddCors(options =>
{
    // Scientific v2 data is public: any site may read it, but only with GET.
    options.AddPolicy(PublicScienceCorsPolicy, policy => policy
        .AllowAnyOrigin()
        .WithMethods("GET", "OPTIONS")
        .AllowAnyHeader()
        .WithExposedHeaders("ETag", "Retry-After"));

    options.AddPolicy(ElementCorsPolicy, policy => policy
        .WithOrigins(corsOrigins.ToArray())
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseRequestLogging();
app.UseGlobalExceptionHandling();

app.UseRouting();
app.UseCors(ElementCorsPolicy);
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api/v2"),
    branch => branch.UseResponseCompression());

app.UseRateLimiter();

// After the per-IP limiter, so refused requests count against their sender too.
app.UseMiddleware<CrossOriginGuardMiddleware>();

// Must run before YARP so protected routes are rejected without reaching a backend.
app.UseMiddleware<ApiKeyValidationMiddleware>();

app.MapReverseProxy();
app.MapStandardOpsEndpoints("Element.Gateway", new Dictionary<string, string>
{
    ["catalog"] = "/api/v1",
    ["auth"] = "/api/v1/auth/login",
    ["orders"] = "/api/v1/orders",
});

try
{
    Log.Information("Starting Element Gateway Proxy...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Gateway host terminated unexpectedly");
    Environment.ExitCode = 1; // non-zero so the container runtime sees a failure, not a clean exit
}
finally
{
    Log.CloseAndFlush();
}

// Configured origins (or local dev defaults) plus PUBLIC_WEB_ORIGIN when a public host is deployed.
static List<string> ResolveCorsOrigins(IConfiguration configuration)
{
    var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()?.ToList()
        ?? ["http://localhost:3000", "http://localhost:5173", "http://127.0.0.1:3000", "http://127.0.0.1:5173"];

    var publicOrigin = configuration["PUBLIC_WEB_ORIGIN"]
        ?? Environment.GetEnvironmentVariable("PUBLIC_WEB_ORIGIN");
    if (string.IsNullOrWhiteSpace(publicOrigin))
        return origins;

    var normalizedOrigin = publicOrigin.Trim().TrimEnd('/');
    if (!origins.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase))
        origins.Add(normalizedOrigin);

    return origins;
}

/// <summary>Makes the generated entry-point class public so the integration tests can host the gateway with WebApplicationFactory.</summary>
public partial class Program { }
