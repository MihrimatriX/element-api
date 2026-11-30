using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Element.Shared.ApiKeys;
using StackExchange.Redis;

namespace Element.Gateway.Middleware.ApiKeyValidation;

/// <summary>
/// Outcome of checking a caller's credential (an API key or a web session): who the caller is, their
/// per-second quota, and the error to return when it failed.
/// </summary>
public sealed class ApiKeyValidationContext
{
    public Guid UserId { get; set; }
    public int RateLimitTps { get; set; } = 10;
    public bool IsActive { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
    public int StatusCode { get; set; } = 200;
}

/// <summary>
/// Validates an X-API-Key in three steps: format check, who the key belongs to, and a per-key
/// requests-per-second limit in Redis. The owner comes from Redis when identity-service confirmed the key in
/// the last 30 seconds and from identity-service otherwise. identity-service marks a key in Redis the moment it
/// is revoked, so a revoked key is refused on its next request and not when the entry runs out (ADR 0007).
/// </summary>
public static class ApiKeyValidator
{
    private const string LiveKeyPrefix = "ele_live_";
    // "ele_live_" (9 characters) followed by 32 random characters.
    private const int LiveKeyLength = 41;
    private const string RateLimitPrefix = "ratelimit:";
    private const string DefaultIdentityUrl = "http://localhost:5001";
    private const string InternalApiKeyName = "INTERNAL_API_KEY";
    private const string InvalidKeyMessage = "API Key is invalid or inactive.";

    private static readonly TimeSpan IdentityTimeout = TimeSpan.FromSeconds(5);
    // Each counter covers one second; Redis drops it shortly after that second is over.
    private static readonly TimeSpan RateCounterLifetime = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions IdentityJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Runs every check in order and stops at the first failure. Also stores the SHA-256 of the key in
    /// <c>HttpContext.Items["HashedApiKey"]</c> and sets the X-RateLimit-* response headers.
    /// </summary>
    public static async Task<(bool Ok, ApiKeyValidationContext Context)> ValidateApiKeyAsync(
        HttpContext context,
        string apiKey,
        IConnectionMultiplexer redisMultiplexer,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration)
    {
        var validation = new ApiKeyValidationContext();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Reject(validation, StatusCodes.Status401Unauthorized,
                "API Key is missing. Please provide it in the 'X-API-Key' header.");
        }

        if (!apiKey.StartsWith(LiveKeyPrefix) || apiKey.Length != LiveKeyLength)
        {
            return Reject(validation, StatusCodes.Status400BadRequest,
                "API Key format is invalid. It should start with 'ele_live_' followed by 32 characters.");
        }

        var redisDb = redisMultiplexer.GetDatabase();
        var hashedKey = HashKey(apiKey);
        context.Items["HashedApiKey"] = hashedKey;

        var remembered = await ReadRememberedKeyAsync(redisDb, hashedKey);
        if (remembered == ApiKeyCacheEntry.Revoked)
        {
            return Reject(validation, StatusCodes.Status401Unauthorized, InvalidKeyMessage);
        }

        if (ApiKeyCacheEntry.TryReadActive(remembered, out var rememberedUserId, out var rememberedRateLimit))
        {
            validation.UserId = rememberedUserId;
            validation.RateLimitTps = rememberedRateLimit;
        }
        else
        {
            IdentityValidationResponse? identityAnswer;
            try
            {
                identityAnswer = await AskIdentityAsync(context, apiKey, httpClientFactory, configuration);
            }
            catch (Exception)
            {
                return Reject(validation, StatusCodes.Status503ServiceUnavailable,
                    "Identity Service is temporarily unavailable.");
            }

            if (identityAnswer is not { IsActive: true })
            {
                // Not remembered: an unknown key costs identity one lookup each time, and the per-IP limit caps those.
                return Reject(validation, StatusCodes.Status401Unauthorized, InvalidKeyMessage);
            }

            validation.UserId = identityAnswer.UserId == Guid.Empty ? identityAnswer.Id : identityAnswer.UserId;
            validation.RateLimitTps = identityAnswer.RateLimitTps;
            await RememberKeyAsync(redisDb, hashedKey, validation.UserId, validation.RateLimitTps);
        }

        validation.IsActive = true;

        bool isWithinQuota;
        try
        {
            isWithinQuota = await CountRequestAndCheckQuotaAsync(context, redisDb, hashedKey, validation.RateLimitTps);
        }
        catch (Exception)
        {
            // Fail closed: without Redis we cannot enforce the quota.
            return Reject(validation, StatusCodes.Status429TooManyRequests, "Rate limiter unavailable.");
        }

        if (!isWithinQuota)
        {
            context.Response.Headers["Retry-After"] = "1";
            return Reject(validation, StatusCodes.Status429TooManyRequests, "Rate limit exceeded. Too many requests.");
        }

        return (true, validation);
    }

    /// <summary>
    /// What Redis holds for this key: a confirmed owner, the revoked mark, or nothing. A Redis that cannot be
    /// read counts as nothing, so the key is checked with identity-service as if there were no cache.
    /// </summary>
    private static async Task<string?> ReadRememberedKeyAsync(IDatabase redisDb, string hashedKey)
    {
        try
        {
            return await redisDb.StringGetAsync(ApiKeyCacheEntry.RedisKey(hashedKey));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Stores the confirmed owner for <see cref="ApiKeyCacheEntry.ActiveFor"/>, but only where nothing is
    /// stored: if identity-service revoked the key while this request was asking about it, its revoked mark
    /// is already there and must stay. Failing to store only means the next request asks identity again.
    /// </summary>
    private static async Task RememberKeyAsync(IDatabase redisDb, string hashedKey, Guid userId, int rateLimitTps)
    {
        try
        {
            await redisDb.StringSetAsync(
                ApiKeyCacheEntry.RedisKey(hashedKey),
                ApiKeyCacheEntry.Active(userId, rateLimitTps),
                ApiKeyCacheEntry.ActiveFor,
                When.NotExists);
        }
        catch (Exception)
        {
            // Nothing to undo: the key was confirmed, it is only not remembered.
        }
    }

    /// <summary>
    /// Posts the raw key to identity-service's internal validate endpoint.
    /// Returns null when identity answers with a non-success status (unknown key); throws when identity is down (5xx, timeout, network).
    /// </summary>
    private static async Task<IdentityValidationResponse?> AskIdentityAsync(
        HttpContext context,
        string apiKey,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration)
    {
        var identityUrl = configuration["IdentityServiceInternalUrl"] ?? DefaultIdentityUrl;
        var client = httpClientFactory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{identityUrl}/api/v1/internal/api-keys/validate");
        request.Content = JsonContent.Create(new { RawKey = apiKey });

        var internalKey = configuration[InternalApiKeyName];
        if (!string.IsNullOrEmpty(internalKey))
            request.Headers.TryAddWithoutValidation(InternalApiKeyName, internalKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(IdentityTimeout);

        using var response = await client.SendAsync(request, timeout.Token);
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException("Identity unavailable");

        if (!response.IsSuccessStatusCode)
            return null;

        var content = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<IdentityValidationResponse>(content, IdentityJsonOptions);
    }

    /// <summary>
    /// Increments the Redis counter of this caller for the current second, writes the X-RateLimit-* headers,
    /// and returns false once the count goes over <paramref name="limitPerSecond"/>. The caller is an API key
    /// (its hash) or, for a web session, the account. Throws when Redis cannot be reached.
    /// </summary>
    internal static async Task<bool> CountRequestAndCheckQuotaAsync(
        HttpContext context,
        IDatabase redisDb,
        string callerId,
        int limitPerSecond)
    {
        var currentSecond = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var counterKey = $"{RateLimitPrefix}{callerId}:{currentSecond}";

        var requestCountThisSecond = await redisDb.StringIncrementAsync(counterKey);
        if (requestCountThisSecond == 1)
            await redisDb.KeyExpireAsync(counterKey, RateCounterLifetime);

        var remaining = Math.Max(0, limitPerSecond - requestCountThisSecond);
        context.Response.Headers["X-RateLimit-Limit"] = limitPerSecond.ToString();
        context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString();

        return requestCountThisSecond <= limitPerSecond;
    }

    internal static (bool Ok, ApiKeyValidationContext Context) Reject(
        ApiKeyValidationContext validation,
        int statusCode,
        string errorMessage)
    {
        validation.StatusCode = statusCode;
        validation.ErrorMessage = errorMessage;
        return (false, validation);
    }

    // Only the hash is used as a Redis key, so raw keys never land in Redis.
    private static string HashKey(string rawKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed class IdentityValidationResponse
    {
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public bool IsActive { get; set; }
        public int RateLimitTps { get; set; }
    }
}
