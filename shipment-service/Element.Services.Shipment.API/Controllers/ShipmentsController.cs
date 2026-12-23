using Element.Services.Shipment.Core.Application;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Shipment.API.Controllers;

/// <summary>
/// Read-only REST API over the shipments. Internal: every request needs INTERNAL_API_KEY
/// (<see cref="Security.InternalKeyFilter"/>). The gateway publishes only the track route; it sends the key and
/// sets X-User-Id from the caller's API key.
/// </summary>
[ApiController]
[Route("api/v1/shipments")]
public class ShipmentsController(IShipmentQueries shipments) : ControllerBase
{
    /// <summary>Header set by the gateway after it validates the caller's API key.</summary>
    private const string UserIdHeader = "X-User-Id";

    /// <summary>Search shipments by order, tracking number, status or free-text query, newest first and paged.</summary>
    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] Guid? orderId,
        [FromQuery] string? tracking,
        [FromQuery] string? status,
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ShipmentSearch.DefaultPageSize,
        CancellationToken ct = default) =>
        Ok(await shipments.SearchAsync(new ShipmentSearch(orderId, tracking, status, q, page, pageSize), ct));

    /// <summary>Returns one shipment by its id, or 404 when it does not exist.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        OkOrNotFound(await shipments.FindAsync(id, ct));

    /// <summary>Returns the calling customer's own shipment by its tracking number; every other number is a 404.</summary>
    [HttpGet("track/{trackingNumber}")]
    public async Task<IActionResult> Track(string trackingNumber, CancellationToken ct) =>
        Guid.TryParse(Request.Headers[UserIdHeader], out var customerId)
            ? OkOrNotFound(await shipments.FindOwnAsync(trackingNumber, customerId, ct))
            : NotFound();

    private IActionResult OkOrNotFound(ShipmentView? shipment) => shipment is null ? NotFound() : Ok(shipment);
}
