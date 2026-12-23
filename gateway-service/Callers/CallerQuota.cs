namespace Element.Gateway.Callers;

/// <summary>
/// The per-second quota of a caller who is already known, the last step for an API key and for a session alike.
/// It fails closed: a request that cannot be counted is refused.
/// </summary>
public sealed class CallerQuota(IRequestCounter counter, TimeProvider clock)
{
    /// <summary>Counts this request against <paramref name="callerId"/> and accepts <paramref name="userId"/> while the quota lasts.</summary>
    public async Task<CallerCheck> SpendAsync(Guid userId, string callerId, int requestsPerSecond)
    {
        QuotaUsage usage;
        try
        {
            var second = clock.GetUtcNow().ToUnixTimeSeconds();
            usage = new QuotaUsage(requestsPerSecond, await counter.AddAsync(callerId, second));
        }
        catch (UnavailableException)
        {
            return new CallerCheck.CallerStoreUnavailable();
        }

        return usage.IsExceeded ? new CallerCheck.QuotaExceeded(usage) : new CallerCheck.Accepted(userId, usage);
    }
}
