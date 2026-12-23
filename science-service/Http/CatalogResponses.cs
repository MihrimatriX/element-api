using System.Globalization;
using System.Text.Json;
using Element.Science.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Http;

/// <summary>Answers a request from a catalog: reads it with <see cref="CatalogRequest"/>, asks the catalog, writes JSON or CSV with its headers.</summary>
public static class CatalogResponses
{
    // Proxies and clients allow 8 KB or less for all headers of an answer together.
    private const int MaxLinkHeaderLength = 4096;

    /// <summary>One record by any of its identifiers. Shows the full record unless the caller asks for less.</summary>
    public static IActionResult Read(this ScientificCatalog catalog, HttpRequest request, string identifier) => ApiResult.Answer(request, () =>
    {
        var fields = CatalogRequest.Fields(catalog, request.Query, defaultView: "full");
        return catalog.Find(identifier) is { } record
            ? ApiResult.Json(writer => fields.Write(writer, record))
            : catalog.NotFound(request, identifier);
    });

    /// <summary>
    /// A page of matches as JSON or CSV, with X-Total-Count and Link headers.
    /// <paramref name="always"/> is a condition of the address itself, on top of the caller's filters.
    /// </summary>
    public static IActionResult List(this ScientificCatalog catalog, HttpRequest request, RecordFilter? always = null) => ApiResult.Answer(request, () =>
    {
        var fields = CatalogRequest.Fields(catalog, request.Query, defaultView: "summary");
        var isCsv = QueryValues.IsCsv(request.Query);
        var pageRequest = CatalogRequest.Page(request.Query);
        var query = CatalogRequest.Query(catalog, request.Query);
        if (always != null)
            query = query with { Filters = [.. query.Filters, always] };

        var page = pageRequest.Of(catalog.Select(query));
        var next = PageLink(request, page.Next, pageRequest.Size);
        var prev = PageLink(request, page.Previous, pageRequest.Size);
        SetListHeaders(request.HttpContext.Response.Headers, page.Count, next, prev);

        if (isCsv)
            return ApiResult.Csv(request, catalog.Kind.Name, target => fields.WriteCsv(target, page.Rows));

        return ApiResult.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("info");
            JsonSerializer.Serialize(
                writer,
                new { page.Count, page.Pages, Page = pageRequest.Number, PageSize = pageRequest.Size, Next = next, Prev = prev },
                JsonText.Options);
            writer.WriteStartArray("results");
            foreach (var record in page.Rows)
                fields.Write(writer, record);
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    });

    /// <summary>One random record out of the ones that match the list filters. Never cached.</summary>
    public static IActionResult Random(this ScientificCatalog catalog, HttpRequest request) => ApiResult.Answer(request, () =>
    {
        var fields = CatalogRequest.Fields(catalog, request.Query, defaultView: "full");
        var matches = catalog.Select(CatalogRequest.Query(catalog, request.Query));
        if (matches.Count == 0)
            return ApiResult.Problem(request, 404, "No matching record", "No record matches all of these filters. Remove one or widen it.");

        var record = matches[System.Random.Shared.Next(matches.Count)];
        return ApiResult.Uncached(writer => fields.Write(writer, record));
    });

    /// <summary>The 404 of an identifier that names no record here.</summary>
    public static IActionResult NotFound(this ScientificCatalog catalog, HttpRequest request, string identifier)
    {
        var search = Links.Search(identifier.Length <= SearchPhrase.MaxLength ? identifier : null);
        return ApiResult.Problem(request, 404, "Scientific record not found",
            $"'{identifier}' is unknown. Use {catalog.Kind.IdentifierHint}, or look for it with {search}");
    }

    // The body has the same links, so a caller loses nothing when a very long query makes the header too big to send safely.
    private static void SetListHeaders(IHeaderDictionary headers, int count, string? next, string? prev)
    {
        headers["X-Total-Count"] = count.ToString(CultureInfo.InvariantCulture);

        (string? Url, string Rel)[] links = [(next, "next"), (prev, "prev")];
        var link = string.Join(", ", links.Where(link => link.Url != null).Select(link => $"<{link.Url}>; rel=\"{link.Rel}\""));
        if (link.Length is > 0 and <= MaxLinkHeaderLength)
            headers.Link = link;
    }

    // Same query string (filters, fields ...) with only page and pageSize replaced.
    // Query keys are case-insensitive: echoing "Page=2" next to the new "page" made the link a 400.
    private static string? PageLink(HttpRequest request, int? page, int pageSize)
    {
        if (page == null)
            return null;

        var keptParameters = request.Query
            .Where(parameter => !parameter.Key.Equals("page", StringComparison.OrdinalIgnoreCase)
                && !parameter.Key.Equals("pageSize", StringComparison.OrdinalIgnoreCase))
            .SelectMany(parameter => parameter.Value.Select(value => new KeyValuePair<string, string?>(parameter.Key, value)));

        KeyValuePair<string, string?>[] pagingParameters =
        [
            new("page", page.Value.ToString(CultureInfo.InvariantCulture)),
            new("pageSize", pageSize.ToString(CultureInfo.InvariantCulture)),
        ];

        return request.Path + QueryString.Create(keptParameters.Concat(pagingParameters));
    }
}
