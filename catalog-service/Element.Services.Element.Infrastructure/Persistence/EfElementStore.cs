using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Element.Infrastructure.Persistence;

/// <summary>The elements to change, locked with <c>SELECT … FOR UPDATE</c> until the transaction ends.</summary>
public sealed class EfElementStore(ElementDbContext context) : IElementStore
{
    public async Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        // Inside a consumer MassTransit has opened the transaction already and commits it after the consumer
        // returns, together with the inbox row and the outgoing messages.
        if (context.Database.CurrentTransaction is not null)
        {
            return await WorkAndSaveAsync(work, ct);
        }

        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        var result = await WorkAndSaveAsync(work, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public Task<ChemicalElement?> LockAsync(ElementSymbol symbol, CancellationToken ct)
    {
        RequireTransaction();
        return context.ChemicalElements
            .FromSql($"""SELECT * FROM "ChemicalElements" WHERE lower("Symbol") = {symbol.Key} FOR UPDATE""")
            .FirstOrDefaultAsync(ct);
    }

    // Both reads of several rows lock in Id order: a stock copy and a price tick wait for each other instead of
    // deadlocking.
    public async Task<IReadOnlyList<ChemicalElement>> LockAsync(IReadOnlyCollection<ElementSymbol> symbols, CancellationToken ct)
    {
        RequireTransaction();
        var keys = symbols.Select(symbol => symbol.Key).ToArray();
        return await context.ChemicalElements
            .FromSql($"""SELECT * FROM "ChemicalElements" WHERE lower("Symbol") = ANY({keys}) ORDER BY "Id" FOR UPDATE""")
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ChemicalElement>> LockAllAsync(CancellationToken ct)
    {
        RequireTransaction();
        return await context.ChemicalElements
            .FromSql($"""SELECT * FROM "ChemicalElements" ORDER BY "Id" FOR UPDATE""")
            .ToListAsync(ct);
    }

    private async Task<T> WorkAndSaveAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var result = await work(ct);
        await context.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>Without a transaction Postgres gives the lock back at once, and the caller would believe it holds it.</summary>
    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Elements can only be locked inside InTransactionAsync.");
        }
    }
}
