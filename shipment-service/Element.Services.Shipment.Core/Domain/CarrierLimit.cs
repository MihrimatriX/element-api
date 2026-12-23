namespace Element.Services.Shipment.Core.Domain;

/// <summary>The weight from which the carrier refuses an order. Zero or less: the carrier takes every order.</summary>
public sealed record CarrierLimit(decimal Grams)
{
    public bool Refuses(PaidOrder order) => Grams > 0 && order.Grams >= Grams;
}
