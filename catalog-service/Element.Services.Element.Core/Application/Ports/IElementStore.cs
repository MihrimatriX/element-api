using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>
/// The elements to change, each locked for the transaction it was read in. Two writers of one element therefore wait
/// for each other instead of overwriting each other's price or stock. Several rows are always locked in the same
/// order, so two writers cannot deadlock.
/// </summary>
public interface IElementStore
{
    /// <summary>
    /// Runs <paramref name="work"/> as one transaction: everything it changed is saved when it returns, nothing when
    /// it throws. A message handler already runs in the transaction of its inbox; the work then joins that one and
    /// is committed together with "this message was handled".
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);

    /// <summary>Reads and locks one element; null when the catalogue has no such symbol.</summary>
    Task<ChemicalElement?> LockAsync(ElementSymbol symbol, CancellationToken ct);

    /// <summary>Reads and locks the elements with these symbols; unknown symbols are missing from the result.</summary>
    Task<IReadOnlyList<ChemicalElement>> LockAsync(IReadOnlyCollection<ElementSymbol> symbols, CancellationToken ct);

    /// <summary>Reads and locks every element.</summary>
    Task<IReadOnlyList<ChemicalElement>> LockAllAsync(CancellationToken ct);
}
