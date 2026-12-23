using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>A display name in the two languages every record has.</summary>
public sealed record LocalName(string Tr, string En);

/// <summary>The short form of an element that every analysis endpoint uses.</summary>
public sealed record MiniElement(int AtomicNumber, string Symbol, LocalName Names)
{
    /// <summary>The short form of a full element record.</summary>
    public static MiniElement Of(JsonObject element) => new(
        element["atomic_number"]!.GetValue<int>(),
        element["symbol"]!.GetValue<string>(),
        NamesOf(element));

    /// <summary>The Turkish and English name of an element or compound record.</summary>
    public static LocalName NamesOf(JsonObject record) => new(
        record["names"]!["tr"]!.GetValue<string>(),
        record["names"]!["en"]!.GetValue<string>());
}
