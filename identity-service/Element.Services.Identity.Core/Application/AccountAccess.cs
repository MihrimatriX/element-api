using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>Keys and sessions that stopped working in one transaction and that the gateway has to hear about.</summary>
public sealed record ClosedAccess(IReadOnlyCollection<SecretHash> KeyHashes, IReadOnlyCollection<Guid> SessionIds);

/// <summary>
/// Everything that acts for an account without its password: open sessions, API keys, and webhooks, which go on
/// sending the account's orders to an address. A new password and the deletion of the account cut all of it off,
/// because whoever knew the old password may have opened any of it.
/// </summary>
public sealed class AccountAccess(
    ISessionRepository sessions, IApiKeyRepository keys, IWebhookRepository webhooks, IGatewayKeyCache gateway)
{
    /// <summary>
    /// Ends every session, revokes every active key and deletes every webhook of an account the caller's
    /// transaction has locked, so the new password (or the deletion) and this commit together or not at all.
    /// </summary>
    public async Task<ClosedAccess> CutOffAsync(Guid userId, DateTime now)
    {
        var active = await keys.ListActiveAsync(userId);
        foreach (var key in active)
        {
            key.Revoke();
        }

        await webhooks.RemoveAllAsync(userId);
        return new ClosedAccess([.. active.Select(key => key.KeyHash)], await sessions.EndAllAsync(userId, now));
    }

    /// <summary>
    /// Tells the gateway, which would otherwise trust a key for up to 30 more seconds and an access token until
    /// it runs out. Call it after the commit: a mark for a key that is still valid would lock its owner out.
    /// </summary>
    public async Task TellGatewayAsync(ClosedAccess closed)
    {
        await gateway.MarkRevokedAsync(closed.KeyHashes);
        await gateway.MarkSessionsEndedAsync(closed.SessionIds);
    }
}
