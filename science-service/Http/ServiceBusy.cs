using System.Globalization;
using System.Threading.RateLimiting;

namespace Element.Science.Http;

/// <summary>The 503 of a service that has as much to do as it can carry. It costs next to nothing, so it comes at once.</summary>
public static class ServiceBusy
{
    // Honest bursts are over in this time.
    private const int RetryAfterSeconds = 5;

    /// <summary>Writes the problem with its Retry-After.</summary>
    public static Task WriteAsync(HttpContext context)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Too many answers at once",
            detail: "The service is sending as much as it can. Wait for Retry-After, then ask again; smaller pages and compression (Accept-Encoding: br, gzip) help.",
            instance: context.Request.Path.Value).ExecuteAsync(context);
    }
}

/// <summary>Turns requests away while <see cref="ServiceCapacity.OpenRequests"/> are open. A request is open until its reader has the answer.</summary>
public sealed class OpenRequestLimit(RequestDelegate next, ServiceCapacity capacity)
{
    private readonly ConcurrencyLimiter _places = new(new() { PermitLimit = capacity.OpenRequests });

    /// <summary>Calls the next middleware when there is a place, otherwise answers 503. The health check always gets through.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        using var place = context.Request.Path.StartsWithSegments("/health") ? null : _places.AttemptAcquire();
        Delivery.Begin(context);
        await (place is { IsAcquired: false } ? ServiceBusy.WriteAsync(context) : next(context));
        await Delivery.CompleteAsync(context, capacity.TimeToTakeTheRest);
    }
}
