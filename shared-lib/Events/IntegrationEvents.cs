namespace Element.Shared.Events;

// Message contracts shared by the .NET, Node (order-service) and Java (wallet/inventory) services.
// The type names and the "Element.Shared.Events" namespace form the MassTransit message URN:
// renaming a type or a property silently breaks the other languages.

/// <summary>Published by order-service when a new order is placed; starts the order saga.</summary>
public record OrderSubmittedEvent(
    Guid OrderId,
    Guid CustomerId,
    string ElementSymbol,
    decimal Quantity,
    decimal TotalPrice
);

/// <summary>Stock for the order was reserved successfully.</summary>
public record StockReservedEvent(
    Guid OrderId
);

/// <summary>Stock could not be reserved for the order (for example, not enough stock).</summary>
public record StockReservationFailedEvent(
    Guid OrderId,
    string Reason
);

/// <summary>Asks the wallet to debit credits once stock is reserved.</summary>
public record PaymentRequestedEvent(
    Guid OrderId,
    Guid CustomerId,
    decimal Amount,
    string ElementSymbol,
    decimal Quantity
);

/// <summary>The wallet debited the payment successfully.</summary>
public record PaymentProcessedEvent(
    Guid OrderId
);

/// <summary>The payment failed (for example, insufficient balance).</summary>
public record PaymentFailedEvent(
    Guid OrderId,
    string Reason
);

/// <summary>Refunds credits that were already debited after an order is cancelled or times out.</summary>
public record PaymentRefundRequestedEvent(
    Guid OrderId,
    Guid CustomerId,
    string? ElementSymbol = null,
    decimal? Quantity = null
);

/// <summary>Writes the purchased grams into the customer's holdings once the shipment is complete.</summary>
public record AssetsCreditedEvent(
    Guid OrderId,
    Guid CustomerId,
    string ElementSymbol,
    decimal Quantity,
    decimal TotalPrice,
    string CompoundSlug,
    string? ProductLabel = null
);

/// <summary>Releases reserved stock when an order is cancelled or fails.</summary>
public record OrderStockReleaseEvent(
    Guid OrderId,
    string ElementSymbol,
    decimal Quantity
);

/// <summary>
/// Published once for every set of market prices that changed together: every element after a simulator
/// tick, one element after an order or a desk sale. One message per change, not one per element.
/// </summary>
public record ElementPricesChangedEvent(
    DateTime ChangedAt,
    IReadOnlyList<ElementPriceItem> Prices
);

/// <summary>One element's new last price inside an <see cref="ElementPricesChangedEvent"/>.</summary>
public record ElementPriceItem(
    string Symbol,
    decimal Price
);

/// <summary>Permanently deducts the reserved stock once an order completes successfully.</summary>
public record OrderCompletedEvent(
    Guid OrderId,
    string ElementSymbol,
    decimal Quantity
);

/// <summary>Carries the saga's new order status (and optional error / tracking number) to listeners such as notification-service.</summary>
public record UpdateOrderStatusEvent(
    Guid OrderId,
    string Status,
    string? ErrorMessage = null,
    string? TrackingNumber = null,
    Guid? CustomerId = null
);

/// <summary>Desk sale: the vault is debited, the catalog returns the stock and the last price is pushed down.</summary>
public record ElementSoldEvent(
    string ElementSymbol,
    decimal Grams,
    Guid CustomerId
);

/// <summary>
/// Published by inventory-service after every stock change, with the stored level of each changed symbol.
/// A symbol's version grows by one per change, so a service that keeps a copy takes a level only when it is
/// not older than the one it has (messages can arrive late or twice).
/// </summary>
public record StockLevelsChangedEvent(
    IReadOnlyList<StockLevelItem> Items
);

/// <summary>One symbol's shelf: total grams, the part held for open orders, and the version of the stock row.</summary>
public record StockLevelItem(
    string Symbol,
    decimal StockGrams,
    decimal ReservedGrams,
    long Version
);

/// <summary>
/// Published by identity-service when an account is deleted, and once more after its follow-up delay so
/// that records an order still in flight wrote in the meantime go too. Every service that keeps data under
/// the user's id deletes it; handling the event a second time must do no harm.
/// </summary>
public record UserDeletedEvent(
    Guid UserId,
    DateTime DeletedAt
);
