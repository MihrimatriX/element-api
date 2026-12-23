using System.Text.Encodings.Web;
using System.Text.Json;

namespace Element.Science.Catalog;

/// <summary>How every answer spells JSON: snake_case names, as in the records, and text as it is instead of \u escapes.</summary>
public static class JsonText
{
    /// <summary>
    /// The relaxed encoder leaves "ı", "&amp;", "+" and "&gt;" readable. It is unsafe only inside an HTML page;
    /// these answers are application/json with nosniff.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
