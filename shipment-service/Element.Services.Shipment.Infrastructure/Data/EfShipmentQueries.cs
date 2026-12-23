using System.Linq.Expressions;
using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Shipment.Infrastructure.Data;

/// <summary>Reads the "Shipments" rows for the API.</summary>
public sealed class EfShipmentQueries(ShipmentDbContext context) : IShipmentQueries
{
    private static readonly Expression<Func<ShipmentRecord, ShipmentView>> ToView = row => new ShipmentView(
        row.Id, row.OrderId, row.CustomerId, row.ElementSymbol, row.Quantity, row.Status, row.TrackingNumber, row.CreatedAt, row.DispatchedAt);

    private IQueryable<ShipmentRecord> Rows => context.Shipments.AsNoTracking();

    public async Task<ShipmentPage> SearchAsync(ShipmentSearch search, CancellationToken ct)
    {
        var rows = Rows;
        if (search.OrderId is { } orderId)
        {
            rows = rows.Where(row => row.OrderId == orderId);
        }

        if (search.TrackingNumber is { } number)
        {
            rows = rows.Where(row => row.TrackingNumber != null && row.TrackingNumber.Contains(number));
        }

        if (search.Status is { } status)
        {
            rows = rows.Where(row => row.Status == status);
        }

        if (search.Text is { } text)
        {
            rows = rows.Where(row =>
                (row.TrackingNumber != null && row.TrackingNumber.Contains(text)) ||
                row.ElementSymbol.Contains(text) ||
                row.CustomerId.Contains(text) ||
                row.OrderId.ToString().Contains(text));
        }

        var count = await rows.CountAsync(ct);
        // The id decides between rows of the same instant, so a row cannot move from one page to another.
        var results = await rows
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id)
            .Skip(search.Offset)
            .Take(search.PageSize)
            .Select(ToView)
            .ToListAsync(ct);
        return new ShipmentPage(count, search.Page, search.PageSize, results);
    }

    public Task<ShipmentView?> FindAsync(Guid id, CancellationToken ct) =>
        Rows.Where(row => row.Id == id).Select(ToView).FirstOrDefaultAsync(ct);

    public Task<ShipmentView?> FindOwnAsync(string trackingNumber, Guid customerId, CancellationToken ct)
    {
        var owner = customerId.ToString();
        return Rows
            .Where(row => row.TrackingNumber == trackingNumber && row.CustomerId.ToLower() == owner)
            .Select(ToView)
            .FirstOrDefaultAsync(ct);
    }
}
