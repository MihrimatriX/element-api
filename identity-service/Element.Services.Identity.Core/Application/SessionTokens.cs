namespace Element.Services.Identity.Core.Application;

/// <summary>
/// What a sign-in or a renewal hands to the caller. <see cref="RefreshToken"/> is null only when the current one
/// cannot be named again (<see cref="Entities.RefreshOutcome.JustReplaced"/>): then the browser keeps what it has.
/// </summary>
public sealed record SessionTokens(
    Guid UserId,
    Guid SessionId,
    string AccessToken,
    TimeSpan AccessTokenLifetime,
    string? RefreshToken,
    DateTime SessionExpiresAt)
{
    /// <summary>Only the ids: both tokens are credentials and must not end up in a log line.</summary>
    public override string ToString() => $"SessionTokens {{ UserId = {UserId}, SessionId = {SessionId} }}";
}
