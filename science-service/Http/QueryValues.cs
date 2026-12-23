using System.Globalization;
using Element.Science.Catalog;
using Microsoft.AspNetCore.WebUtilities;

namespace Element.Science.Http;

/// <summary>
/// Reads single query parameters. An empty value means "not given"; anything unusable throws an <see cref="InvalidQueryException"/>.
/// A repeated parameter reads as one comma-separated value, so it extends a list and is refused as a number.
/// </summary>
public static class QueryValues
{
    /// <summary>A comma-separated list of 1 to <paramref name="max"/> values; empty when the parameter is not given.</summary>
    public static string[] List(IQueryCollection query, string name, int max)
    {
        var items = Items(query[name].ToString());
        if (items.Length > max || items.Contains(""))
            throw new InvalidQueryException($"{name} takes 1 to {max} comma-separated values, none of them empty.");

        return items;
    }

    /// <summary>The items of a comma-separated value as they are written. One trailing comma is no extra item; any other gap is an empty one.</summary>
    public static string[] Items(string value)
    {
        if (value == "")
            return [];

        var items = value.Split(',', StringSplitOptions.TrimEntries);
        return items is [_, .., ""] ? items[..^1] : items;
    }

    /// <summary>
    /// The text of a formula or equation, in which '+' has a meaning. A form-encoded query string writes a blank as '+', so a '+'
    /// typed into a URL by hand arrives as a blank. A value that also holds %20 was not form-encoded
    /// (browsers send "Na+ + Cl-" as "Na+%20+%20Cl-"): there '+' is still a plus sign.
    /// </summary>
    public static string FormulaText(HttpRequest request, string name)
    {
        foreach (var parameter in new QueryStringEnumerable(request.QueryString.Value))
        {
            if (!parameter.DecodeName().Span.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;

            var encoded = parameter.EncodedValue.ToString();
            return encoded.Contains("%20", StringComparison.Ordinal)
                ? Uri.UnescapeDataString(encoded).TrimEnd()
                : parameter.DecodeValue().ToString();
        }

        return "";
    }

    /// <summary>An integer from 1 to <paramref name="max"/>, or <paramref name="fallback"/> when the parameter is not given.</summary>
    public static int PositiveInt(IQueryCollection query, string name, int fallback, int max)
    {
        var value = query[name].ToString();
        if (value == "")
            return fallback;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= max)
            return number;

        throw new InvalidQueryException($"{name} must be between 1 and {max}.");
    }

    /// <summary>A finite number with a decimal point (never a comma), or null when the parameter is not given.</summary>
    public static double? Number(IQueryCollection query, string name)
    {
        var value = query[name].ToString();
        if (value == "")
            return null;

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            return number;

        throw new InvalidQueryException($"{name} must be a finite number such as 7.8 or 1.5e3.");
    }

    /// <summary>One of <paramref name="allowed"/> as it is spelled there, whatever case the caller used; the first of them when the parameter is not given.</summary>
    public static string OneOf(IQueryCollection query, string name, params string[] allowed)
    {
        var value = query[name].ToString();
        if (value == "")
            return allowed[0];

        return allowed.FirstOrDefault(choice => choice.Equals(value, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidQueryException($"{name} must be one of: {string.Join(", ", allowed)}.");
    }

    /// <summary>True for format=csv, false for format=json and when the parameter is not given.</summary>
    public static bool IsCsv(IQueryCollection query) => OneOf(query, "format", "json", "csv") == "csv";
}
