namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>
/// Opens the one database transaction of a use case. Every port that stores something joins it. A transaction
/// that is disposed without <see cref="ITransaction.CommitAsync"/> leaves nothing behind.
/// </summary>
public interface ITransactions
{
    Task<ITransaction> BeginAsync(CancellationToken ct = default);
}

public interface ITransaction : IAsyncDisposable
{
    /// <summary>Writes what the use case changed and commits it.</summary>
    Task CommitAsync(CancellationToken ct = default);
}
