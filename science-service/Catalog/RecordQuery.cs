using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>
/// Which records a caller wants, and in what order. Its parts check themselves when they are created,
/// so a query that exists can always be answered.
/// </summary>
public sealed record RecordQuery
{
    /// <summary>Free text the record must contain; null for no text search.</summary>
    public SearchPhrase? Phrase { get; init; }

    /// <summary>Conditions a record must meet, all of them.</summary>
    public IReadOnlyList<RecordFilter> Filters { get; init; } = [];

    /// <summary>The only records to choose from, in the order to return them; null for the whole catalogue.</summary>
    public IReadOnlyList<JsonObject>? Only { get; init; }

    /// <summary>Sort keys, most important first; empty keeps the order of <see cref="Only"/> or of the snapshot.</summary>
    public IReadOnlyList<SortKey> Sort { get; init; } = [];
}

/// <summary>Page number and size inside the limits of the API.</summary>
public sealed record PageRequest
{
    /// <summary>Size of a page when the caller does not say.</summary>
    public const int DefaultSize = 30;

    /// <summary>Largest page; big enough for a whole catalogue in one request.</summary>
    public const int MaxSize = 250;

    /// <summary>A page of 1 to <see cref="MaxSize"/> records.</summary>
    public PageRequest(int number, int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        Number = number;
        Size = size;
    }

    /// <summary>Counted from 1. A number past the last page is an empty page, not an error.</summary>
    public int Number { get; }

    /// <summary>Records per page.</summary>
    public int Size { get; }

    /// <summary>Cuts this page out of all matches.</summary>
    public RecordPage Of(IReadOnlyList<JsonObject> matches)
    {
        // Long math so a huge page number cannot overflow the skip count.
        var skipCount = (int)Math.Min((long)(Number - 1) * Size, matches.Count);
        var pages = Math.Max(1, (int)Math.Ceiling(matches.Count / (double)Size));
        return new RecordPage(matches.Skip(skipCount).Take(Size).ToArray(), matches.Count, pages, this);
    }
}

/// <summary>One page of matches and its place among them.</summary>
public sealed record RecordPage(IReadOnlyList<JsonObject> Rows, int Count, int Pages, PageRequest Request)
{
    /// <summary>The next page number, or null on the last page.</summary>
    public int? Next => Request.Number < Pages ? Request.Number + 1 : null;

    /// <summary>The previous page number, or null when that is not a page of these matches.</summary>
    public int? Previous => Request.Number > 1 && Request.Number - 1 <= Pages ? Request.Number - 1 : null;
}
