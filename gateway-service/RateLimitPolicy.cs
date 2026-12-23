using System.Globalization;
using System.Threading.RateLimiting;
using Element.Shared.Http;
using Microsoft.AspNetCore.RateLimiting;

namespace Element.Gateway;

/// <summary>
/// Per-IP fixed-window quotas at the gateway edge (stock Caddy has no rate_limit plugin, so edge limiting lives here).
/// Keep these numbers and the documentation in sync:
///   POST /api/v1/auth/register, password/forgot, email/send-verification → 5 / min (sign-up spam, mail bombing)
///   other POST /api/v1/auth/*  → 15 / min  (login; identity also locks an account after 5 failures / 15 min)
///   everything else            → 60 / 10 s (anonymous traffic, and POST /api/v1/auth/session/*: renewing or
///                                ending a session needs a 256-bit token, not a guessable password, and every
///                                signed-in browser behind one address does it every quarter of an hour)
/// On top of its window, a request is counted while its answer is open, where answers can stay open:
///   GET /api/v1/market/stream → 20 open streams per IP
///   /api/v2/*                 → 40 open answers per IP
/// "Per IP" is per IPv4 address or IPv6 /64 network (ClientIp.ResolveNetwork). The counters live in this process:
/// two gateway instances would each allow the full numbers. The per-caller limit of protected routes is separate
/// and shared through Redis (see CallerQuota).
/// </summary>
public static class RateLimitPolicy
{
    private const string RegisterPath = "/api/v1/auth/register";
    private const string AuthPathPrefix = "/api/v1/auth";
    private const string SessionPathPrefix = "/api/v1/auth/session";

    // Anonymous endpoints that create accounts or send mail share the tight "register" bucket.
    private static readonly string[] RegisterBucketPaths =
    [
        RegisterPath,
        "/api/v1/auth/password/forgot",
        "/api/v1/auth/email/send-verification",
    ];

    public const int RegisterPermitLimit = 5;
    public static readonly TimeSpan RegisterWindow = TimeSpan.FromMinutes(1);

    public const int AuthPermitLimit = 15;
    public static readonly TimeSpan AuthWindow = TimeSpan.FromMinutes(1);

    public const int PublicPermitLimit = 60;
    public static readonly TimeSpan PublicWindow = TimeSpan.FromSeconds(10);

    /// <summary>The live price stream. One request stays open for minutes, so a window of requests does not bound it.</summary>
    public const string StreamPath = "/api/v1/market/stream";

    /// <summary>
    /// Streams one IP may hold open at a time. Generous on purpose: an office or a campus shares one address,
    /// and a page that is refused keeps working by polling.
    /// </summary>
    public const int StreamConnectionsPerIp = 20;

    /// <summary>
    /// Answers of the scientific API one IP may have open at a time. The largest is 1.6 MB and waits in memory for its
    /// reader; without this number a client that reads slowly gathers sixty more every ten seconds.
    /// An address that reads normally does not get here: its window lets six requests a second through, so forty are
    /// open only when an answer takes almost seven seconds on average. A page may also ask for everything at once
    /// (Promise.all over HTTP/2): bursts of 60 records and of 30 full lists passed with 40, and lost a third or more with 20.
    /// </summary>
    public const int ScienceAnswersPerIp = 40;

    private const string SciencePathPrefix = "/api/v2";
    private const string NotCounted = "";

    /// <summary>
    /// The gateway's limiter: every request passes its per-IP window, and a live stream or a scientific answer must
    /// also find one of its IP's places free. The place is given back when the response ends, however it ends.
    /// </summary>
    public static PartitionedRateLimiter<HttpContext> CreateLimiter() => PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var (partitionKey, permitLimit, window) = Resolve(context);
            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            });
        }),
        PartitionedRateLimiter.Create<HttpContext, string>(ResolveOpen));

    /// <summary>The places for open answers of a request's IP: live streams, the scientific API, or no such limit.</summary>
    public static RateLimitPartition<string> ResolveOpen(HttpContext context)
    {
        if (IsStreamRequest(context.Request))
            return Places("stream", StreamConnectionsPerIp);
        if (IsScienceRequest(context.Request))
            return Places("science", ScienceAnswersPerIp);
        return RateLimitPartition.GetNoLimiter(NotCounted);

        RateLimitPartition<string> Places(string kind, int places) => RateLimitPartition.GetConcurrencyLimiter(
            $"{kind}:{ClientIp.ResolveNetwork(context)}", _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = places,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            });
    }

    /// <summary>Picks the quota bucket (partition key, permit count, window) for a request based on its client IP, method and path.</summary>
    public static (string PartitionKey, int PermitLimit, TimeSpan Window) Resolve(HttpContext context)
    {
        var clientIp = ClientIp.ResolveNetwork(context);

        if (IsRegisterBucketRequest(context.Request))
            return ($"register:{clientIp}", RegisterPermitLimit, RegisterWindow);

        if (IsPost(context.Request)
            && context.Request.Path.StartsWithSegments(AuthPathPrefix)
            && !context.Request.Path.StartsWithSegments(SessionPathPrefix))
            return ($"auth:{clientIp}", AuthPermitLimit, AuthWindow);

        return ($"public:{clientIp}", PublicPermitLimit, PublicWindow);
    }

    /// <summary>
    /// Writes the 429 answer: a JSON problem body (sign-up attempts get a friendlier message) and a
    /// Retry-After header, so a well-behaved client waits for the window instead of guessing and hammering.
    /// </summary>
    public static async ValueTask WriteRejectionAsync(OnRejectedContext rejection, CancellationToken cancellationToken)
    {
        var httpContext = rejection.HttpContext;
        var windowIsFull = rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter);
        if (windowIsFull)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
            httpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        var detail = "Too many requests. Please try again later.";
        // Only a window knows when it opens again; otherwise it was the places for open answers that ran out.
        if (IsScienceRequest(httpContext.Request) && !windowIsFull)
        {
            httpContext.Response.Headers.RetryAfter = "1"; // an answer that is being read is gone in less
            detail = "Too many answers to this address are still open. Read them to the end or close them, then try again.";
        }
        else if (IsSignUpRequest(httpContext.Request))
        {
            detail = "Too many sign-up attempts from this address. Wait a minute and try again.";
        }
        else if (IsStreamRequest(httpContext.Request))
        {
            detail = "Too many requests or open live price streams from this address. Close one, or read /api/v1/market/board instead.";
        }

        await ProblemResponse.WriteAsync(
            httpContext, StatusCodes.Status429TooManyRequests, "Rate Limit Exceeded", detail, cancellationToken);
    }

    /// <summary>True for <c>POST /api/v1/auth/register</c> only; selects the friendlier sign-up 429 message.</summary>
    internal static bool IsSignUpRequest(HttpRequest request) =>
        IsPost(request) && request.Path.StartsWithSegments(RegisterPath);

    /// <summary>True for <c>GET /api/v1/market/stream</c>, the only long-lived response the gateway proxies.</summary>
    internal static bool IsStreamRequest(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && request.Path.Equals(StreamPath, StringComparison.OrdinalIgnoreCase);

    private static bool IsScienceRequest(HttpRequest request) => request.Path.StartsWithSegments(SciencePathPrefix);

    private static bool IsRegisterBucketRequest(HttpRequest request) =>
        IsPost(request) && RegisterBucketPaths.Any(path => request.Path.StartsWithSegments(path));

    private static bool IsPost(HttpRequest request) => HttpMethods.IsPost(request.Method);
}
