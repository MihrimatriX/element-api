using Element.Services.Identity.Core.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// Writes the marks of ended sessions that the gateway's Redis has not taken yet
/// (<see cref="SessionService.MarkOwedAsync"/>): Redis was away, or this service stopped, right after the session
/// was ended.
/// </summary>
public sealed class EndedSessionMarkJob(
    IServiceScopeFactory scopes,
    IOptions<WebSessionOptions> options,
    ILogger<EndedSessionMarkJob> logger) : PeriodicJob<SessionService>(scopes, options.Value.EndedMarkRetryEvery, logger)
{
    /// <inheritdoc />
    protected override Task RunAsync(SessionService service, CancellationToken ct) => service.MarkOwedAsync();
}
