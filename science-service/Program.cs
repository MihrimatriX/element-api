using System.Globalization;
using System.IO.Compression;
using System.Threading.RateLimiting;
using Element.Science;
using Element.Science.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

// The scientific v2 API, and the static web app when there is one in wwwroot.
// No database, broker or accounts; the two JSON snapshots are the only data.

const int DefaultRequestsPerMinute = 300;
const int OpenRequestsPerClient = 40; // same number as in the gateway, which counts instead of this service when it is in front
const int OpenFilesPerClient = 100; // a page of the site loads dozens of files at once

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    // A reader that is slower than this on average is cut off, so nobody holds memory and a place for hours. The slowest
    // phone networks are faster, and a full list is 0.2 MB when it is compressed.
    options.Limits.MinResponseDataRate = new MinDataRate(bytesPerSecond: 4096, gracePeriod: TimeSpan.FromSeconds(10));
    // Each connection costs memory, most of all one that never finishes its headers.
    options.Limits.MaxConcurrentConnections = 5000;
    options.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
});
builder.WebHost.UseSockets(options =>
{
    // All a caller has to say is one address and some headers. By default 1 MB of a body that nobody reads is taken in as well.
    options.MaxReadBufferSize = 16 * 1024;
    // A write is over when the kernel has all of it, so the answer is either in FinishedAnswers or in the kernel's buffer.
    options.MaxWriteBufferSize = 1;
    // The kernel's buffers are memory of this container as well, and by itself Linux lets them grow to 4 MB and more for
    // each connection. The connections a listener accepts get its sizes.
    options.CreateBoundListenSocket = endpoint =>
    {
        var listener = SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
        listener.SendBufferSize = 64 * 1024;
        listener.ReceiveBufferSize = 16 * 1024;
        return listener;
    };
});
builder.Services.AddControllers(options => options.Filters.Add<JsonOnlyFilter>()).ConfigureApiBehaviorOptions(options =>
    // A blank path segment (/elements/%20) is refused by the framework before the action runs; answer it like every other bad query.
    options.InvalidModelStateResponseFactory = context => ApiResult.BadQuery(
        context.HttpContext.Request,
        string.Join(" ", context.ModelState.Values.SelectMany(value => value.Errors).Select(error => error.ErrorMessage))));
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "text/csv"];
});
// Browsers get Brotli. At this level it is smaller than gzip for every answer here and as quick; every higher level
// needs about 9 MB for each compressor.
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
// Same policy as web-app/nginx.conf. Without it index.html gets heuristic caching and can point at deleted /assets after a redeploy.
builder.Services.Configure<StaticFileOptions>(options => options.OnPrepareResponse = file =>
    file.Context.Response.Headers.CacheControl = StaticFileCacheControl(file.Context.Request.Path));
// Answers preflights. The headers of the answers themselves are set below, for callers without an Origin too.
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .AllowAnyOrigin()
    .WithMethods("GET", "HEAD", "OPTIONS")
    .AllowAnyHeader()));
// Behind a reverse proxy (host Caddy, a platform ingress) the TCP peer is the proxy, so the per-IP limiter
// would put every visitor in one bucket. Take the client from X-Forwarded-For, but only when the peer is
// loopback or on a private network: a caller that reaches this port directly cannot spoof its way past the limit.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    foreach (var privateNetwork in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fc00::/7" })
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(privateNetwork));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // 0 turns the limit off, for a host behind the gateway, which already counts per client.
    var requestsPerMinute = builder.Configuration.GetValue("Api:RequestsPerMinute", DefaultRequestsPerMinute);
    options.GlobalLimiter = requestsPerMinute <= 0 ? null : PartitionedRateLimiter.CreateChained(
        // Only /api is counted per minute; the files of the site are not.
        PartitionedRateLimiter.Create<HttpContext, string>(context => IsApi(context)
            ? RateLimitPartition.GetFixedWindowLimiter(Client(context), _ => new() { PermitLimit = requestsPerMinute, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetNoLimiter("site")),
        PartitionedRateLimiter.Create<HttpContext, (string, bool)>(context => RateLimitPartition.GetConcurrencyLimiter(
            (Client(context), IsApi(context)),
            key => new() { PermitLimit = key.Item2 ? OpenRequestsPerClient : OpenFilesPerClient })));
    options.OnRejected = async (rejection, _) =>
    {
        var context = rejection.HttpContext;
        var seconds = rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Clamp((int)Math.Ceiling(retryAfter.TotalSeconds), 1, 60)
            : 1; // too many open at once: a place is free as soon as one of them is read
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Rate Limit Exceeded",
            detail: "Too many requests. Wait for Retry-After before retrying.",
            instance: context.Request.Path.Value).ExecuteAsync(context);
    };
});

builder.Services.AddSingleton<ServiceCapacity>();
builder.Services.AddSingleton<FinishedAnswers>();

// Load before becoming ready; broken or empty snapshots must fail startup.
builder.Services.AddSingleton(new ScienceData());

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<RequestIdMiddleware>();
app.Use((context, next) =>
{
    // On the way out, because the exception handler clears the headers that are already set.
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        // Always, not only when the request names an Origin: answers are public for an hour, and a shared cache
        // would hand the copy it made for a script without these headers to a browser on another site.
        headers.AccessControlAllowOrigin = "*";
        headers.AccessControlExposeHeaders = "ETag, Retry-After, Link, X-Total-Count, X-Request-Id";
        if (context.Response.StatusCode >= StatusCodes.Status400BadRequest)
            headers.CacheControl = "no-store";
        // Otherwise the connections of a refused crowd stay open for two minutes and there is none left for others.
        if (context.Response.StatusCode is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable)
            headers.Connection = "close";
        return Task.CompletedTask;
    });
    return next(context);
});
app.UseMiddleware<OpenRequestLimit>(); // around the exception handler: a 500 is an answer to deliver as well
app.UseExceptionHandler(handler => handler.Run(context => Results.Problem(
    statusCode: StatusCodes.Status500InternalServerError,
    title: "Scientific catalog unavailable",
    detail: "The request could not be answered. Try again; if it keeps failing, report the X-Request-Id of this response.",
    instance: context.Request.Path.Value).ExecuteAsync(context)));
app.UseResponseCompression();
app.UseCors();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    await next(context);
    // Here as well as in OpenRequestLimit: until then it is one of the open requests of its client.
    await Delivery.CompleteAsync(context, context.RequestServices.GetRequiredService<ServiceCapacity>().TimeToTakeTheRest);
});

app.MapControllers();
string[] readMethods = [HttpMethods.Get, HttpMethods.Head]; // uptime monitors ask with HEAD
app.MapMethods("/health", readMethods, () => Results.Json(new { status = "Healthy", service = "Element.Science" }));
app.MapMethods("/health/live", readMethods, () => Results.Json(new { status = "Healthy" }));
app.MapMethods("/health/ready", readMethods, () => Results.Json(new { status = "Healthy" }));
app.MapMethods("/info", readMethods, () => Results.Json(new
{
    name = "Element.Science",
    version = "2.0",
    dependencies = Array.Empty<string>(),
    api = "/api/v2/elements",
}));

// API misses must stay JSON 404s; they must never fall through to the SPA.
app.MapFallback("/api/{**path}", UnmatchedRequest.Answer);

if (app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapFallbackToFile("index.html");
}
else
{
    // API-only image: there is no site to fall back to.
    app.MapMethods("/", readMethods, () => Results.Redirect("/api/v2"));
    app.MapFallback("{**path}", UnmatchedRequest.Answer);
}

app.Run();

static bool IsApi(HttpContext context) => context.Request.Path.StartsWithSegments("/api");

// An IPv4 address or an IPv6 network.
static string Client(HttpContext context) => ClientNetwork.Of(context.Connection.RemoteIpAddress);

// Hashed build assets are immutable, media/brand images change rarely, everything else (index.html) must revalidate.
static string StaticFileCacheControl(PathString path)
{
    if (path.StartsWithSegments("/assets"))
        return "public, max-age=31536000, immutable";
    if (path.StartsWithSegments("/media") || path.StartsWithSegments("/brand"))
        return "public, max-age=604800";
    return "no-cache";
}

/// <summary>Makes the generated entry-point class public so test hosts (WebApplicationFactory) can reference it.</summary>
public partial class Program { }
