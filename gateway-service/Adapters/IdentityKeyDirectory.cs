using System.Net;
using Element.Gateway.Callers;

namespace Element.Gateway.Adapters;

/// <summary>
/// Asks identity-service's internal endpoint whose key it is, and translates the answer: 200 with an active key
/// is an owner, 401 that says so is nobody, and everything else is not an answer about the key.
/// </summary>
public sealed class IdentityKeyDirectory(
    IHttpClientFactory clients, IConfiguration configuration, ILogger<IdentityKeyDirectory> logger) : IApiKeyDirectory
{
    /// <summary>Name of the HTTP client, configured in Program.cs.</summary>
    public const string ClientName = "identity-service";

    private const string DefaultAddress = "http://localhost:5001";
    private const string ValidatePath = "/api/v1/internal/api-keys/validate";
    // Same name is used for the config key and the header identity-service checks.
    private const string InternalApiKeyName = "INTERNAL_API_KEY";

    // identity-service answers 401 for a key it does not know and for a gateway it does not know; only the text
    // (InternalKeysController) tells them apart. If it ever changes, unknown keys get 503 and the integration test
    // UnknownKey_Is401EveryTime_AndIsNotRemembered says so.
    private const string KeyIsNobodys = "Invalid or inactive API Key.";

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(5);

    public async Task<ApiKeyOwner?> FindOwnerAsync(ApiKey key, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(AnswerWithin);
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, (configuration["IdentityServiceInternalUrl"] ?? DefaultAddress) + ValidatePath);
            request.Content = JsonContent.Create(new { RawKey = key.Raw });
            request.Headers.TryAddWithoutValidation(InternalApiKeyName, configuration[InternalApiKeyName]);

            using var response = await clients.CreateClient(ClientName).SendAsync(request, limit.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized
                && (await response.Content.ReadAsStringAsync(limit.Token)).Contains(KeyIsNobodys))
                return null;

            // Our configuration, not the customer's key: this hits every key that is not remembered.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new UnauthorizedAccessException(
                    $"it refused the gateway itself ({(int)response.StatusCode}). {InternalApiKeyName} must be the same in both services.");

            response.EnsureSuccessStatusCode();
            var answer = await response.Content.ReadFromJsonAsync<Answer>(limit.Token)
                ?? throw new InvalidDataException("The answer is empty.");
            return answer.IsActive ? new ApiKeyOwner(answer.UserId, answer.RateLimitTps) : null;
        }
        // A caller that hung up is not an outage: its cancellation passes through.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // An outage passes; a wrong setting stays until somebody repairs it.
            logger.Log(
                exception is UnauthorizedAccessException ? LogLevel.Error : LogLevel.Warning,
                "identity-service did not say whose API key it is: {Failure}", exception.Message);
            throw new UnavailableException("identity-service", exception);
        }
    }

    private sealed record Answer(Guid UserId, bool IsActive, int RateLimitTps);
}
