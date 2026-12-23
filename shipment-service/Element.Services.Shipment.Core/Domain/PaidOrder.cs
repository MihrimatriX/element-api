namespace Element.Services.Shipment.Core.Domain;

/// <summary>
/// The order the carrier is asked to ship, already paid for. It belongs to an account, because the shipment is
/// shown to that account only and is erased with it.
/// </summary>
public sealed record PaidOrder
{
    public PaidOrder(Guid id, Guid customerId, string elementSymbol, decimal grams)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A shipment needs an order.", nameof(id));
        }

        if (customerId == Guid.Empty)
        {
            throw new ArgumentException("A shipment needs an owner.", nameof(customerId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(elementSymbol);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(grams);
        Id = id;
        CustomerId = customerId;
        ElementSymbol = elementSymbol;
        Grams = grams;
    }

    public Guid Id { get; }

    public Guid CustomerId { get; }

    public string ElementSymbol { get; }

    public decimal Grams { get; }
}
