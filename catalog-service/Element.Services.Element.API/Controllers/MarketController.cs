using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Element.API.Controllers;

/// <summary>
/// Market-wide views of the simulated KREDI prices: one row per element with last, bid/ask
/// and 24h change, so the web app can draw the ticker tape and heatmap in a single call.
/// </summary>
[ApiController]
[Route("api/v1/market")]
[ResponseCache(Duration = 5)]
public class MarketController : ControllerBase
{
    private const int DefaultMoversLimit = 12;
    private const int MaxMoversLimit = 50;

    private readonly MarketQueries _market;

    public MarketController(MarketQueries market) => _market = market;

    /// <summary>Top absolute 24h movers for the ticker tape.</summary>
    [HttpGet("movers")]
    [ProducesResponseType(typeof(IEnumerable<BoardRow>), 200)]
    public async Task<IActionResult> Movers([FromQuery] int limit = DefaultMoversLimit, CancellationToken ct = default) =>
        Ok(await _market.MoversAsync(limit is < 1 or > MaxMoversLimit ? DefaultMoversLimit : limit, ct));

    /// <summary>Last + 24h Δ for every element (periodic heatmap). One call, not 118 tickers.</summary>
    [HttpGet("board")]
    [ProducesResponseType(typeof(IEnumerable<BoardRow>), 200)]
    public async Task<IActionResult> Board(CancellationToken ct = default) => Ok(await _market.BoardAsync(ct));
}
