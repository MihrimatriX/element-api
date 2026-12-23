using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// Calls one use case of <typeparamref name="TService"/> at a fixed interval, each time in a scope of its own.
/// A run that fails is logged and tried again at the next interval, so what a job looks for has to stay in the
/// database until it is done.
/// </summary>
public abstract class PeriodicJob<TService>(IServiceScopeFactory scopes, TimeSpan every, ILogger logger) : BackgroundService
    where TService : notnull
{
    /// <summary>One run.</summary>
    protected abstract Task RunAsync(TService service, CancellationToken ct);

    /// <summary>Runs until the host stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await RunAsync(scope.ServiceProvider.GetRequiredService<TService>(), stoppingToken);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "{Job} failed; it runs again in {Interval}", GetType().Name, every);
        }
    }
}
