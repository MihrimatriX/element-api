namespace Element.Services.Element.Core.Entities;

/// <summary>A periodic-table category (e.g. "noble gas") used to group elements and build category links. Seed data, never changed.</summary>
public sealed class ElementCategory
{
    public int Id { get; init; }

    /// <summary>Category name exactly as stored on elements, e.g. "noble gas".</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>URL-safe key, e.g. "noble-gas".</summary>
    public string Slug { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;
}
