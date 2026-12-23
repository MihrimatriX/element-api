using Element.Services.Compound.Infrastructure.Entities;

namespace Element.Services.Compound.Infrastructure.Catalogue;

/// <summary>
/// Where the products come from. There are fewer than 200, so they are read as a whole and filtered here
/// (<see cref="CompoundFilter"/>), not in SQL: text a caller typed never reaches the database.
/// </summary>
public interface ICompoundReader
{
    /// <summary>Every product. The list is shared between requests: read it, never change it.</summary>
    Task<IReadOnlyList<ChemicalCompound>> AllAsync(CancellationToken ct);
}
