namespace Element.Gateway.Callers;

/// <summary>
/// Finds out who presented an API key, in three steps that stop at the first refusal: does it look like a key,
/// whose is it, and is that key within its quota. The owner is taken from memory when identity-service confirmed
/// the key in the last 30 seconds. A revocation is written into the same memory the moment it happens, so a
/// revoked key is refused on its next request and not when the memory runs out (ADR 0007).
/// </summary>
public sealed class ApiKeyAuthenticator(IRememberedKeys remembered, IApiKeyDirectory directory, CallerQuota quota)
{
    /// <summary>Checks the value of the X-API-Key header; empty when the caller sent none.</summary>
    public async Task<CallerCheck> CheckAsync(string presentedKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(presentedKey))
            return new CallerCheck.KeyMissing();

        if (ApiKey.Parse(presentedKey) is not { } key)
            return new CallerCheck.KeyMalformed();

        ApiKeyOwner? owner;
        switch (await RecallAsync(key))
        {
            case RememberedKey.Revoked:
                return new CallerCheck.KeyInvalid();

            case RememberedKey.Confirmed confirmed:
                owner = confirmed.Owner;
                break;

            default:
                try
                {
                    owner = await directory.FindOwnerAsync(key, cancellationToken);
                }
                catch (UnavailableException)
                {
                    return new CallerCheck.IdentityUnavailable();
                }

                // Not remembered: an unknown key costs identity-service one lookup each time, and the per-IP limit caps those.
                if (owner is null)
                    return new CallerCheck.KeyInvalid();

                await RememberAsync(key, owner);
                break;
        }

        return await quota.SpendAsync(owner.UserId, key.Hash, owner.RequestsPerSecond);
    }

    // A memory that cannot be read counts as empty: identity-service is asked, and it knows of every revocation.
    private async Task<RememberedKey?> RecallAsync(ApiKey key)
    {
        try
        {
            return await remembered.FindAsync(key);
        }
        catch (UnavailableException)
        {
            return null;
        }
    }

    // The key was confirmed whether or not it can be remembered; the next request asks again.
    private async Task RememberAsync(ApiKey key, ApiKeyOwner owner)
    {
        try
        {
            await remembered.RememberAsync(key, owner);
        }
        catch (UnavailableException)
        {
        }
    }
}
