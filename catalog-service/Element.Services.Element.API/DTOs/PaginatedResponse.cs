namespace Element.Services.Element.API.DTOs;

/// <summary>Paging block of a list response: total count, page count and ready-to-follow next/prev links.</summary>
public class PaginationInfo
{
    public int Count { get; set; }
    public int Pages { get; set; }
    public string? Next { get; set; }
    public string? Prev { get; set; }
}

/// <summary>SWAPI-style list envelope: <c>info</c> for paging plus the <c>results</c> of the current page.</summary>
public class PaginatedResponse<T>
{
    public PaginationInfo Info { get; set; } = new();
    public IEnumerable<T> Results { get; set; } = [];
}

/// <summary>
/// The page a caller asked for. A page below 1 is the first one, a size below 1 is the default, and a size above the
/// maximum is the maximum.
/// </summary>
public readonly record struct PageRequest
{
    public const int DefaultSize = 20;
    private const int MaxSize = 100;

    public PageRequest(int page, int pageSize)
    {
        Page = Math.Max(1, page);
        PageSize = pageSize < 1 ? DefaultSize : Math.Min(pageSize, MaxSize);
    }

    public int Page { get; }
    public int PageSize { get; }

    /// <summary>
    /// Cuts the page out of <paramref name="source"/> and builds its links with <paramref name="link"/>, which gets a
    /// page number. <paramref name="minPages"/> is the page count of an empty list; the two list endpoints differ there.
    /// </summary>
    public PaginatedResponse<TOut> Cut<TIn, TOut>(IReadOnlyList<TIn> source, Func<TIn, TOut> map, Func<int, string> link, int minPages)
    {
        var pages = Math.Max(minPages, (int)Math.Ceiling((double)source.Count / PageSize));
        return new PaginatedResponse<TOut>
        {
            Info = new PaginationInfo
            {
                Count = source.Count,
                Pages = pages,
                Next = Page < pages ? link(Page + 1) : null,
                Prev = Page > 1 ? link(Page - 1) : null
            },
            // long math: (page - 1) * pageSize overflows for huge page values.
            Results = source.Skip((int)Math.Min((long)(Page - 1) * PageSize, int.MaxValue)).Take(PageSize).Select(map).ToList()
        };
    }
}
