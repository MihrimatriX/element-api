namespace Element.Services.Identity.Core.Entities;

/// <summary>The events one webhook wants to hear about: at least one, each of them supported, none twice.</summary>
public sealed class WebhookEvents
{
    /// <summary>A price moved. Goes to every subscriber.</summary>
    public const string PriceUpdated = "price.updated";

    /// <summary>An order moved. Goes to the customer who placed it and to nobody else.</summary>
    public const string OrderUpdated = "order.updated";

    private const char Separator = ',';
    private static readonly string[] Supported = [PriceUpdated, OrderUpdated];

    private WebhookEvents(IReadOnlyList<string> names) => Names = names;

    public IReadOnlyList<string> Names { get; }

    /// <summary>The supported events among the requested names (case and spaces do not matter); null when none is left.</summary>
    public static WebhookEvents? From(IEnumerable<string?>? requested)
    {
        var names = (requested ?? []).Select(NameOf).OfType<string>().Distinct().ToArray();
        return names.Length == 0 ? null : new WebhookEvents(names);
    }

    /// <summary>The supported event a caller means by <paramref name="text"/>, or null when there is no such event.</summary>
    public static string? NameOf(string? text)
    {
        var name = text?.Trim().ToLowerInvariant();
        return Supported.Contains(name) ? name : null;
    }

    /// <summary>The names in one column of a subscription, e.g. "price.updated,order.updated".</summary>
    public override string ToString() => string.Join(Separator, Names);

    /// <summary>The names in a stored column.</summary>
    internal static string[] Split(string stored) =>
        stored.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
