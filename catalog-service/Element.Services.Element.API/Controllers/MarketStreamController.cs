using System.Globalization;
using Element.Services.Element.API.Streaming;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Element.API.Controllers;

/// <summary>
/// Live prices as Server-Sent Events, so a page does not have to ask for the board every few seconds.
/// The stream carries changes only: read <c>GET /api/v1/market/board</c> once for the starting state.
/// </summary>
[ApiController]
[Route("api/v1/market/stream")]
public class MarketStreamController : ControllerBase
{
    private const int BusyRetryAfterSeconds = 30;

    private readonly PriceStreamHub _hub;
    private readonly IHostApplicationLifetime _lifetime;

    public MarketStreamController(PriceStreamHub hub, IHostApplicationLifetime lifetime)
    {
        _hub = hub;
        _lifetime = lifetime;
    }

    /// <summary>
    /// Opens the stream (<c>text/event-stream</c>). Events: <c>ready</c> once, then <c>prices</c> with
    /// <c>{ changedAt, prices: [{ symbol, last, change24hPct, bid, ask }] }</c> for every change (all elements
    /// about every 15 s, one element right after an order or a desk sale), and <c>ping</c> while nothing changes.
    /// Nothing is replayed after a reconnect. Answers 503 with Retry-After when this replica has no free connection.
    /// </summary>
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IResult Stream(CancellationToken requestAborted)
    {
        var subscription = _hub.TrySubscribe();
        if (subscription is null)
        {
            Response.Headers.RetryAfter = BusyRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Problem(
                title: "Live price stream is full",
                detail: "Too many live connections right now. Read /api/v1/market/board and try the stream again later.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        // The events free the place when they end, but nobody reads them when the client is gone before the first one.
        HttpContext.Response.RegisterForDispose(subscription);

        // Ends with the request, and with the host: an open stream must not hold up a shutdown.
        var closed = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, _lifetime.ApplicationStopping);
        HttpContext.Response.RegisterForDispose(closed);
        return TypedResults.ServerSentEvents(
            PriceStreamEvents.ReadAsync(subscription, PriceStreamEvents.KeepAliveInterval, closed.Token));
    }
}
