namespace Element.Services.Element.Core.Domain;

/// <summary>
/// Domain event: the last price of an element is now <paramref name="Price"/>. Raised by the element itself on every
/// price move. The price ledger turns it into a history point and into the message other services receive.
/// </summary>
public sealed record PriceChanged(string Symbol, decimal Price, DateTime At);
