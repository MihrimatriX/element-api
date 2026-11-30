using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>Settings of the second announcement of an account deletion (section <c>AccountErasure</c>).</summary>
public class AccountErasureOptions
{
    /// <summary>
    /// How long after the deletion the event is announced again. It has to be longer than an order can stay
    /// in flight, because that is the only thing that can still write for the account: the gateway asks this
    /// service about the API key on every request, so a deleted account is refused at once, and the order saga
    /// gives each of its steps 120 to 180 seconds before it fails the order.
    /// </summary>
    public TimeSpan FollowUpAfter { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>How often the job looks for deletions that owe their follow-up.</summary>
    public TimeSpan CheckEvery { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Background job that announces every account deletion a second time once <see cref="AccountErasureOptions.FollowUpAfter"/>
/// has passed (<see cref="AccountErasureService.SendDueFollowUpsAsync"/>). A failed run is logged and tried
/// again at the next interval; the rows stay until their follow-up is queued.
/// </summary>
public class AccountErasureFollowUp : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly AccountErasureOptions _options;
    private readonly ILogger<AccountErasureFollowUp> _logger;

    /// <summary>Creates the job with the scope factory (the service is scoped), its settings and a logger.</summary>
    public AccountErasureFollowUp(
        IServiceScopeFactory scopes,
        IOptions<AccountErasureOptions> options,
        ILogger<AccountErasureFollowUp> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Runs the check every <see cref="AccountErasureOptions.CheckEvery"/> until the host stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.CheckEvery);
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
            await using var scope = _scopes.CreateAsyncScope();
            var erasures = scope.ServiceProvider.GetRequiredService<AccountErasureService>();
            var sent = await erasures.SendDueFollowUpsAsync(_options.FollowUpAfter, stoppingToken);
            if (sent > 0)
            {
                _logger.LogInformation("Announced {Count} account deletions a second time", sent);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The follow-up of account deletions failed; it runs again in {Interval}", _options.CheckEvery);
        }
    }
}
