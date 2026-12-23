using Element.Services.Compound.Infrastructure.Catalogue;
using Element.Services.Compound.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.Compound.Infrastructure.Persistence;

/// <summary>
/// The product table, kept in memory. The first request after a minute has the table read again in the background and,
/// like every other, gets the list there is: the rows only change on a deploy or by hand, so the last list is right
/// even when the database is slow or away, for however long. Only before the first list do requests wait. One per host.
/// </summary>
public sealed class CompoundSnapshot(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CompoundSnapshot> logger) : ICompoundReader
{
    private static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(10);

    // The read takes milliseconds; one that takes this long hangs, and its connection is better given back.
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private IReadOnlyList<ChemicalCompound>? _last;
    private DateTimeOffset _readAgainAt;
    private Task<IReadOnlyList<ChemicalCompound>>? _running;

    public Task<IReadOnlyList<ChemicalCompound>> AllAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is null && (_last is null || clock.GetUtcNow() >= _readAgainAt))
            {
                // It belongs to no request: whoever gives up stops waiting, and the read goes on for the others.
                _running = Task.Run(ReadAsync, CancellationToken.None);
            }

            return _last is null ? _running!.WaitAsync(ct) : Task.FromResult(_last);
        }
    }

    private async Task<IReadOnlyList<ChemicalCompound>> ReadAsync()
    {
        using var limit = new CancellationTokenSource(ReadLimit, clock);
        try
        {
            var rows = await RowsAsync(limit.Token);
            End(rows, TimeToLive);
            return rows;
        }
        catch (Exception ex)
        {
            End(_last, RetryAfterFailure);
            logger.LogWarning(ex, "The product table could not be read; the list from before is served.");
            if (limit.IsCancellationRequested)
            {
                throw new TimeoutException($"The product table could not be read within {ReadLimit.TotalSeconds:0} seconds.", ex);
            }

            throw;
        }
    }

    private async Task<IReadOnlyList<ChemicalCompound>> RowsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CompoundDbContext>().Compounds.AsNoTracking().ToListAsync(ct);
    }

    private void End(IReadOnlyList<ChemicalCompound>? rows, TimeSpan readAgainIn)
    {
        lock (_gate)
        {
            _last = rows;
            _readAgainAt = clock.GetUtcNow() + readAgainIn;
            _running = null;
        }
    }
}
