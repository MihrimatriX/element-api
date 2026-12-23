using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Services;

/// <summary>
/// The clock of the simulated market: calls <see cref="TickMarket"/> every few seconds and once an hour deletes the
/// price history nobody reads any more. What a tick does to the prices is decided there and in the element.
/// </summary>
public sealed class PriceSimulator(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PriceSimulator> logger) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);

    // Readers need at most 24h (board/ticker) or the last N points; 2 days keeps margin at ~1.4M rows.
    private static readonly TimeSpan HistoryRetention = TimeSpan.FromDays(2);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;

    /// <summary>Runs one tick per interval until the host stops; a failed tick is logged and the loop continues.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Price simulator started: one tick every {Seconds} s.", TickInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TickInterval, clock, stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                var moved = await scope.ServiceProvider.GetRequiredService<TickMarket>().ExecuteAsync(stoppingToken);
                // Debug: a line every 15 s would rotate everything else out of the container log.
                logger.LogDebug("Market tick: {Moved} prices moved.", moved);
                await PruneHistoryIfDueAsync(scope.ServiceProvider.GetRequiredService<IPriceLedger>(), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "A market tick failed; the next one follows in {Seconds} s.", TickInterval.TotalSeconds);
            }
        }
    }

    private async Task PruneHistoryIfDueAsync(IPriceLedger ledger, CancellationToken stoppingToken)
    {
        var now = clock.GetUtcNow();
        if (now < _nextPrune)
        {
            return;
        }

        var cutoff = (now - HistoryRetention).UtcDateTime;
        var pruned = await ledger.DeleteBeforeAsync(cutoff, stoppingToken);
        _nextPrune = now + PruneInterval;
        logger.LogInformation("Pruned {Count} price history rows older than {Cutoff:o}.", pruned, cutoff);
    }
}
