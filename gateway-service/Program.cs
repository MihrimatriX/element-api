using Element.Gateway;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using Element.Gateway.Middleware;
using Element.Shared.Extensions;
using Element.Shared.Middleware;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using StackExchange.Redis;
using Yarp.ReverseProxy.Transforms;

// CORS policy names. "PublicScience" is also referenced by the v2 route in appsettings.json.
const string PublicScienceCorsPolicy = "PublicScience";
const string ElementCorsPolicy = "ElementCors";
const string DefaultRedisConnection = "localhost:6379";
// Redis answers in a millisecond or it is not there. RedisConnection can override both.
const string RedisTimeouts = "connectTimeout=2000,asyncTimeout=1000";
const long MaxRequestBodyBytes = 1_048_576; // 1 MB
// A connection that has not finished its headers is unknown to the per-IP limits and costs up to 80 KB. There are places
// for 500 live streams, the 400 answers science-service carries at once, and everything else.
const int MaxConnections = 3000;

var builder = WebApplication.CreateBuilder(args);

// Same 1MB cap as Caddy, so it also holds when the gateway port is reached directly (base compose).
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
    options.Limits.MaxConcurrentConnections = MaxConnections;
    options.AddServerHeader = false;
});
// What waits for a caller or a service that stalls is memory of this container, the kernel's share included.
builder.WebHost.UseSockets(options =>
{
    options.MaxReadBufferSize = UpstreamConnection.BufferBytes; // 1 MB by default: a whole body
    options.CreateBoundListenSocket = endpoint =>
    {
        // Every accepted connection gets the sizes of its listener.
        var listener = SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
        listener.SendBufferSize = listener.ReceiveBufferSize = UpstreamConnection.BufferBytes;
        return listener;
    };
});

builder.AddConsoleLogging("Element.Gateway");

ClientIp.ReadTrustedNetworks(); // throws for a malformed TRUSTED_PROXY_CIDRS

var redisConnection = builder.Configuration.GetValue<string>("RedisConnection") ?? DefaultRedisConnection;
var redisOptions = ConfigurationOptions.Parse($"{RedisTimeouts},{redisConnection}");
redisOptions.AbortOnConnectFail = false;
// Without a connection a command fails at once. The default queues it until it times out, and a protected
// request needs up to three of them.
redisOptions.BacklogPolicy = BacklogPolicy.FailFast;
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisOptions));

// Who is calling a protected route: the rules are in Callers, what they need from outside is in Adapters.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IRememberedKeys, RedisCallerStore>();
builder.Services.AddSingleton<IEndedSessions, RedisCallerStore>();
builder.Services.AddSingleton<IRequestCounter, RedisCallerStore>();
builder.Services.AddSingleton<IApiKeyDirectory, IdentityKeyDirectory>();
builder.Services.AddSingleton<CallerQuota>();
builder.Services.AddSingleton<ApiKeyAuthenticator>();
builder.Services.AddSingleton<SessionAuthenticator>();
builder.Services.AddHttpClient(IdentityKeyDirectory.ClientName)
    // The request carries a raw API key: straight to identity-service, not through a proxy or a redirect.
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        ConnectCallback = UpstreamConnection.OpenAsync,
        UseProxy = false,
        AllowAutoRedirect = false,
    });

// The web session's access token is checked here, with the secret identity-service signs it with (ADR 0009).
// Without it every signed-in page would answer 401, so a gateway that lacks it does not start.
if (string.IsNullOrWhiteSpace(builder.Configuration["JwtSettings:Secret"]))
{
    throw new InvalidOperationException(
        "JWT Secret not configured. Give the gateway the same JwtSettings:Secret as identity-service.");
}

builder.Services.AddSingleton<SessionTokenReader>();

// Routes and how long each service may stay silent (HttpRequest:ActivityTimeout) are in appsettings.json.
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .ConfigureHttpClient((_, handler) => handler.ConnectCallback = UpstreamConnection.OpenAsync)
    .AddTransforms(routes => routes.AddResponseTransform(AwayProblem.LeaveRoomForAMissingBodyAsync));

builder.Services.AddHealthChecks()
    // The connection the requests use, so /health reports what they see. Timeout keeps it answering (Degraded)
    // inside the compose curl timeout (5s) when Redis is slow/unreachable.
    .AddRedis(
        services => services.GetRequiredService<IConnectionMultiplexer>(),
        name: "Redis",
        failureStatus: HealthStatus.Degraded,
        timeout: TimeSpan.FromSeconds(3));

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
    // Scientific v2 data is public: any site may read it, and only read it. science-service sends the same
    // headers when it runs on its own; through the gateway this policy replaces them, so keep the two equal.
    options.AddPolicy(PublicScienceCorsPolicy, policy => policy
        .AllowAnyOrigin()
        .WithMethods("GET", "HEAD", "OPTIONS")
        .AllowAnyHeader()
        // X-Request-Id: the 500 of science-service asks the caller to quote it.
        .WithExposedHeaders("ETag", "Retry-After", "Link", "X-Total-Count", "X-Request-Id"));

    options.AddPolicy(ElementCorsPolicy, policy => policy
        .WithOrigins(corsOrigins.ToArray())
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

var app = builder.Build();

app.UseRequestLogging();
app.UseGlobalExceptionHandling();

app.UseRouting();
app.UseCors(ElementCorsPolicy);
// Every error of the API is a problem that says what to do. Some reach this point with an empty body: the service is
// down, the method has no route here, or ASP.NET Core in the service refused the request before any of its code ran.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePages(status => AwayProblem.WriteMissingBodyAsync(status.HttpContext)));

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
    ["science"] = "/api/v2",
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
