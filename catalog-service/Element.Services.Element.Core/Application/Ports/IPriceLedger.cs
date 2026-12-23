using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>
/// Where price changes are written down. One call records the history points and announces the changes to other
/// services, both inside the current transaction, so a price can never change without its history and its message.
/// </summary>
public interface IPriceLedger
{
    /// <summary>Records changes that happened together: one history point each, one message for all of them.</summary>
    Task RecordAsync(IReadOnlyCollection<PriceChanged> changes, CancellationToken ct);

    /// <summary>Deletes history points from before <paramref name="cutoff"/> and returns how many there were.</summary>
    Task<int> DeleteBeforeAsync(DateTime cutoff, CancellationToken ct);
}
