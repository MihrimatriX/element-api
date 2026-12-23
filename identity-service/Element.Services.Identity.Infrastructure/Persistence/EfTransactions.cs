using Element.Services.Identity.Core.Application.Ports;
using Microsoft.EntityFrameworkCore.Storage;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL transactions at READ COMMITTED. That is enough because every use case that decides something
/// from what it reads locks a row first (the account, or the session of a refresh token).
/// </summary>
public sealed class EfTransactions(IdentityAppDbContext database) : ITransactions
{
    /// <inheritdoc />
    public async Task<ITransaction> BeginAsync(CancellationToken ct = default) =>
        new EfTransaction(database, await database.Database.BeginTransactionAsync(ct));

    private sealed class EfTransaction(IdentityAppDbContext database, IDbContextTransaction transaction) : ITransaction
    {
        public async Task CommitAsync(CancellationToken ct = default)
        {
            await database.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
