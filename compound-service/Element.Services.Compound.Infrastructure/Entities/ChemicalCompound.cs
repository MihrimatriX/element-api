using Element.Shared.Text;

namespace Element.Services.Compound.Infrastructure.Entities;

/// <summary>
/// A sellable learning product tied to one parent element: a compound (e.g. AuCl3),
/// an allotrope, or a plain gram preparation of the element itself. Written once by the seeder and never changed, so
/// every property is set at creation; the two numbers a price is calculated with are always positive.
/// </summary>
public sealed class ChemicalCompound
{
    public Guid Id { get; init; }
    public string Slug { get; init; } = "";
    public string Formula { get; init; } = "";
    public string Name { get; init; } = "";
    public string NameTr { get; init; } = "";

    /// <summary>One of <see cref="CompoundKinds"/>.</summary>
    public string Kind { get; init; } = CompoundKinds.Compound;

    /// <summary>Symbol of the parent element whose market price drives this product's price.</summary>
    public string ElementSymbol { get; init; } = "";

    /// <summary>Grams of the parent element in one unit of this product.</summary>
    public decimal GramsPerUnit { get; init => field = Positive(value); } = 1;

    /// <summary>Price multiplier applied on top of the parent element's price.</summary>
    public decimal PriceMult { get; init => field = Positive(value); } = 1;

    public string Summary { get; init; } = "";
    public string? ImageUrl { get; init; }

    /// <summary>
    /// The texts a search looks in, folded (<see cref="SearchText"/>). Folded once and kept: the product is searched
    /// thousands of times before it is read again, and folding was most of the work of a search.
    /// </summary>
    public IReadOnlyList<string> SearchTexts => field ??= [.. new[] { Slug, Formula, Name, NameTr, ElementSymbol }.Select(SearchText.Fold)];

    private static decimal Positive(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value;
    }
}

/// <summary>The kinds of product, as the API and the database write them.</summary>
public static class CompoundKinds
{
    public const string Allotrope = "allotrope";
    public const string Compound = "compound";
    public const string Preparation = "preparation";

    /// <summary>The kind in <paramref name="text"/>, in any case; <see cref="Compound"/> for anything else.</summary>
    public static string Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        Allotrope => Allotrope,
        Preparation => Preparation,
        _ => Compound
    };
}
