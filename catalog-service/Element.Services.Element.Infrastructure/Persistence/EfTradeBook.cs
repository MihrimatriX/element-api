using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Infrastructure.Persistence;

/// <summary>The trade markers in the StockReservations table; its primary key is what makes a second marker impossible.</summary>
public sealed class EfTradeBook(ElementDbContext context) : ITradeBook
{
    public async Task<TradeMarker?> FindAsync(Guid tradeId, CancellationToken ct) => await context.TradeMarkers.FindAsync([tradeId], ct);

    public void Add(TradeMarker marker) => context.TradeMarkers.Add(marker);
}
