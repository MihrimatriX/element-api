using Element.Services.Element.Core.Domain;
using Element.Services.Element.Infrastructure.Inventory;
using Element.Services.Element.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Services;

/// <summary>
/// Background job that reads the whole shelf from inventory-service and copies it into the element rows: once
/// at startup, then every few minutes. Events keep the copy current between reads (see
/// <see cref="Messaging.Consumers.StockLevelsChangedConsumer"/>); the read covers what events cannot: the first
/// start, symbols whose stock never changed, and an event that was parked after its retries.
/// It never blocks startup: while inventory-service is unreachable the catalogue shows its last copy.
/// </summary>
public class StockShelfSync : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StockShelfSync> _logger;

    public StockShelfSync(IServiceScopeFactory scopeFactory, ILogger<StockShelfSync> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>Copies the shelf until the host stops; after a failed read it tries again sooner and logs the outage once.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = RefreshInterval;
            try
            {
                var changed = await CopyShelfAsync(stoppingToken);
                if (failing || changed > 0)
                {
                    _logger.LogInformation("Stock copied from inventory-service: {Changed} elements changed.", changed);
                }

                failing = false;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                if (!failing)
                {
                    _logger.LogWarning(ex, "Could not copy stock from inventory-service. The catalogue keeps its last copy and retries every {Seconds}s.",
                        RetryDelay.TotalSeconds);
                }

                failing = true;
                wait = RetryDelay;
            }

            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One read and copy; returns how many elements changed. The shelf is read before the transaction, so no row lock waits on HTTP.</summary>
    public async Task<int> CopyShelfAsync(CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var shelf = await scope.ServiceProvider.GetRequiredService<InventoryStockClient>().GetShelfAsync(ct);
        var levels = shelf.Items
            .Where(item => !string.IsNullOrWhiteSpace(item.Symbol))
            .Select(item => new StockLevel(item.Symbol, item.StockGrams, item.ReservedGrams, item.Version))
            .ToList();

        var context = scope.ServiceProvider.GetRequiredService<ElementDbContext>();
        // Rows are locked in Id order, like the price tick, so the two wait for each other instead of deadlocking.
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        var elements = await context.LockAllElementsAsync(ct);
        var changed = StockCopy.ApplyShelf(elements, levels, shelf.DefaultStockGrams);
        await context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return changed;
    }
}
