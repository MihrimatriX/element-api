namespace Element.Science.Http;

/// <summary>Addresses of this API as they appear in answers. The only place that builds them; the catalogue does not know its own URLs.</summary>
public static class Links
{
    /// <summary>The index.</summary>
    public const string Root = "/api/v2";

    /// <summary>One element by symbol.</summary>
    public static string Element(string symbol) => $"{Root}/elements/{symbol.ToLowerInvariant()}";

    /// <summary>The elements with one value of a classification dimension.</summary>
    public static string ElementsWith(string dimension, object value) => $"{Root}/elements?{dimension}={value}";

    /// <summary>One compound by slug.</summary>
    public static string Compound(string slug) => $"{Root}/compounds/{slug}";

    /// <summary>One element property by key.</summary>
    public static string Property(string key) => $"{Root}/properties/{key}";

    /// <summary>The search for a text; null leaves the text open.</summary>
    public static string Search(string? text) => $"{Root}/search?q={(text == null ? "..." : Uri.EscapeDataString(text))}";
}
