using Element.Services.Element.Core.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Services;

/// <summary>
/// Calls <see cref="CopyStockShelf"/> once at startup and then every few minutes. Announced levels keep the copy
/// current in between (see <see cref="Messaging.Consumers.StockLevelsChangedConsumer"/>).
/// It never blocks startup: while inventory-service is unreachable the catalogue shows its last copy.
/// </summary>
public sealed class StockShelfSync(IServiceScopeFactory scopes, TimeProvider clock, ILogger<StockShelfSync> logger) : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    /// <summary>Copies the shelf until the host stops; after a failed read it tries again sooner and logs the outage once.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = RefreshInterval;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var changed = await scope.ServiceProvider.GetRequiredService<CopyStockShelf>().ExecuteAsync(stoppingToken);
                if (failing || changed > 0)
                {
                    logger.LogInformation("Stock copied from inventory-service: {Changed} elements changed.", changed);
                }

                failing = false;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                if (!failing)
                {
                    logger.LogWarning(ex, "Could not copy stock from inventory-service. The catalogue keeps its last copy and retries every {Seconds}s.",
                        RetryDelay.TotalSeconds);
                }

                failing = true;
                wait = RetryDelay;
            }

            try
            {
                await Task.Delay(wait, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
