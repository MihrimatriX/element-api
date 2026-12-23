namespace Element.Services.Shipment.Core.Application;

/// <summary>
/// What to search for. A filter that is null or blank does not filter; a page before the first is the first, and
/// a page size outside 1 to <see cref="MaxPageSize"/> is <see cref="DefaultPageSize"/>, not the nearest limit.
/// </summary>
public sealed record ShipmentSearch
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public ShipmentSearch(Guid? orderId, string? trackingNumber, string? status, string? text, int page, int pageSize)
    {
        OrderId = orderId;
        TrackingNumber = NullIfBlank(trackingNumber);
        Status = NullIfBlank(status);
        Text = NullIfBlank(text)?.Trim();
        Page = Math.Max(page, 1);
        PageSize = pageSize is >= 1 and <= MaxPageSize ? pageSize : DefaultPageSize;
    }

    public Guid? OrderId { get; }

    /// <summary>A part of the tracking number.</summary>
    public string? TrackingNumber { get; }

    /// <summary>The exact status.</summary>
    public string? Status { get; }

    /// <summary>A part of the tracking number, element symbol, customer id or order id.</summary>
    public string? Text { get; }

    public int Page { get; }

    public int PageSize { get; }

    /// <summary>Rows before this page. Stops at the largest int: a page that far out is empty anyway.</summary>
    public int Offset => (int)Math.Min((Page - 1L) * PageSize, int.MaxValue);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
