using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>The trades that have already moved a price. Two rows with one trade id are impossible: the id is the key.</summary>
public interface ITradeBook
{
    /// <summary>The marker of a trade, or null when the trade was never seen. Look after locking the element, not before.</summary>
    Task<TradeMarker?> FindAsync(Guid tradeId, CancellationToken ct);

    /// <summary>Adds a marker to the current transaction.</summary>
    void Add(TradeMarker marker);
}
