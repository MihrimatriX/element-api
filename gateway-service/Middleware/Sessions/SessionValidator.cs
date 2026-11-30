using Element.Gateway.Middleware.ApiKeyValidation;
using Element.Shared.Sessions;
using StackExchange.Redis;

namespace Element.Gateway.Middleware.Sessions;

/// <summary>
/// Validates the access cookie of a web session on a protected route (ADR 0009), in three steps like an API
/// key: the token itself (signature and lifetime, no call to identity-service), whether identity-service
/// marked the session as ended in Redis, and the per-second request limit of the account.
/// </summary>
public static class SessionValidator
{
    /// <summary>
    /// Requests per second one signed-in account may make through the web app, all its tabs and browsers
    /// together. The same number as the highest limit of an API key.
    /// </summary>
    public const int RateLimitTps = 10;

    private const string RateLimitCallerPrefix = "user:";
    private const string SessionEndedMessage = "Session expired. Sign in again.";

    /// <summary>
    /// Runs every check in order and stops at the first failure. A 401 tells the web app to renew the session
    /// (or to sign in again when that fails too). Sets the X-RateLimit-* response headers.
    /// </summary>
    public static async Task<(bool Ok, ApiKeyValidationContext Context)> ValidateAsync(
        HttpContext context,
        string? accessToken,
        SessionTokenReader tokens,
        IConnectionMultiplexer redisMultiplexer)
    {
        var validation = new ApiKeyValidationContext { RateLimitTps = RateLimitTps };

        if (await tokens.ReadAsync(accessToken) is not { } session)
        {
            return ApiKeyValidator.Reject(validation, StatusCodes.Status401Unauthorized, SessionEndedMessage);
        }

        var redisDb = redisMultiplexer.GetDatabase();
        if (await IsMarkedEndedAsync(redisDb, session.SessionId))
        {
            return ApiKeyValidator.Reject(validation, StatusCodes.Status401Unauthorized, SessionEndedMessage);
        }

        validation.UserId = session.UserId;
        validation.IsActive = true;

        bool isWithinQuota;
        try
        {
            isWithinQuota = await ApiKeyValidator.CountRequestAndCheckQuotaAsync(
                context, redisDb, $"{RateLimitCallerPrefix}{session.UserId:N}", RateLimitTps);
        }
        catch (Exception)
        {
            // Fail closed, like an API key: without Redis we cannot enforce the quota.
            return ApiKeyValidator.Reject(validation, StatusCodes.Status429TooManyRequests, "Rate limiter unavailable.");
        }

        if (!isWithinQuota)
        {
            context.Response.Headers["Retry-After"] = "1";
            return ApiKeyValidator.Reject(validation, StatusCodes.Status429TooManyRequests, "Rate limit exceeded. Too many requests.");
        }

        return (true, validation);
    }

    /// <summary>
    /// True when identity-service wrote the ended mark for this session. A Redis that cannot be read counts
    /// as no mark; the quota check that follows needs the same Redis and refuses the request when it is away.
    /// </summary>
    private static async Task<bool> IsMarkedEndedAsync(IDatabase redisDb, Guid sessionId)
    {
        try
        {
            return await redisDb.StringGetAsync(WebSession.EndedMarkRedisKey(sessionId)) == WebSession.EndedMark;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
