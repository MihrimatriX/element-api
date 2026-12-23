using Element.Services.Identity.Core.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>Settings of the second announcement of an account deletion (section <c>AccountErasure</c>).</summary>
public class AccountErasureOptions
{
    /// <summary>
    /// How long after the deletion the event is announced again. It has to be longer than an order can stay
    /// in flight, because that is the only thing that can still write for the account. The gateway remembers a
    /// confirmed API key for 30 seconds, but the deletion marks its keys as revoked there, so a request with one
    /// is refused at once, and after those 30 seconds when the mark could not be written. The order saga gives
    /// each of its steps 120 to 180 seconds before it fails the order, and late answers count for 10 minutes more.
    /// </summary>
    public TimeSpan FollowUpAfter { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>How often the job looks for deletions that owe their follow-up.</summary>
    public TimeSpan CheckEvery { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Background job that announces every account deletion a second time once <see cref="AccountErasureOptions.FollowUpAfter"/>
/// has passed (<see cref="AccountErasureService.SendDueFollowUpsAsync"/>).
/// </summary>
public sealed class AccountErasureFollowUp(
    IServiceScopeFactory scopes,
    IOptions<AccountErasureOptions> options,
    ILogger<AccountErasureFollowUp> logger) : PeriodicJob<AccountErasureService>(scopes, options.Value.CheckEvery, logger)
{
    /// <inheritdoc />
    protected override async Task RunAsync(AccountErasureService service, CancellationToken ct)
    {
        var sent = await service.SendDueFollowUpsAsync(options.Value.FollowUpAfter, ct);
        if (sent > 0)
        {
            logger.LogInformation("Announced {Count} account deletions a second time", sent);
        }
    }
}
