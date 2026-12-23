namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// One sign-in of the web app (ADR 0009). The browser holds the refresh token in an httpOnly cookie and
/// trades it for a new one each time its access token runs out; only hashes of the current token, of the one
/// before it and of their common family are stored. A row exists while the session is open: signing out, a new
/// password, deleting the account and a reused token all delete it, and leave an <see cref="EndedSession"/>.
/// </summary>
public class UserSession
{
    /// <summary>
    /// An account keeps at most this many open sessions; signing in once more ends the one used longest ago.
    /// Without a cap a script that signs in every minute would leave a row behind each time.
    /// </summary>
    public const int MaxOpenPerAccount = 20;

    /// <summary>
    /// For this long after a token was replaced, presenting it again counts as the same browser asking twice
    /// and not as theft. Long enough for two tabs that woke up together or an answer that got lost, and short,
    /// because within it a copied token is answered too. Such a copy is noticed when its holder and the browser
    /// next renew more than this apart.
    /// </summary>
    public static readonly TimeSpan ReplacedTokenGrace = TimeSpan.FromSeconds(10);

    // EF Core materialises rows through this constructor.
    private UserSession()
    {
    }

    /// <summary>The session id. Access tokens carry it as the <c>session_id</c> claim.</summary>
    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>Hash of the refresh token the browser holds now.</summary>
    public SecretHash TokenHash { get; private set; } = null!;

    /// <summary>Hash of the token <see cref="TokenHash"/> replaced; null until the first renewal.</summary>
    public SecretHash? PreviousTokenHash { get; private set; }

    /// <summary>
    /// Hash of what all tokens of this session have in common; finds the session for a token that was replaced
    /// more than one renewal ago. Null for a session opened before families existed, until its next renewal.
    /// </summary>
    public SecretHash? FamilyHash { get; private set; }

    /// <summary>When the user signed in.</summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>When the current token was issued: the sign-in or the last renewal.</summary>
    public DateTime RotatedAt { get; private set; }

    /// <summary>The session ends here unless it is renewed first; every renewal moves it forward.</summary>
    public DateTime ExpiresAt { get; private set; }

    /// <summary>No renewal moves <see cref="ExpiresAt"/> past this: after it the user signs in again.</summary>
    public DateTime LatestEndAt { get; private set; }

    /// <summary>Opens a session at sign-in. Returns the refresh token (sent to the browser once) and the row to store.</summary>
    public static (RefreshToken Token, UserSession Session) Start(Guid userId, DateTime now, SessionLifetimes lifetimes)
    {
        var token = RefreshToken.NewFamily();
        var latestEndAt = now + lifetimes.Longest;
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = token.Hash,
            FamilyHash = token.FamilyHash,
            CreatedAt = now,
            RotatedAt = now,
            ExpiresAt = Earlier(now + lifetimes.Idle, latestEndAt),
            LatestEndAt = latestEndAt,
        };
        return (token, session);
    }

    /// <summary>True until the session's time is up.</summary>
    public bool IsOpen(DateTime now) => now < ExpiresAt;

    /// <summary>
    /// Decides what a presented token is worth and, when it is the current one, replaces it and moves the end of
    /// the session forward (never past <see cref="LatestEndAt"/>). Only ask for a session that was found by this
    /// token: any token that is neither the current one nor the one replaced within
    /// <see cref="ReplacedTokenGrace"/> is <see cref="RefreshOutcome.Reused"/>.
    /// </summary>
    public RefreshOutcome Refresh(RefreshToken presented, DateTime now, SessionLifetimes lifetimes, RenewalKey key)
    {
        if (!IsOpen(now))
        {
            return new RefreshOutcome.Expired();
        }

        var next = presented.Next(key);
        if (presented.Hash.Matches(TokenHash))
        {
            PreviousTokenHash = TokenHash;
            TokenHash = next.Hash;
            FamilyHash = next.FamilyHash;
            RotatedAt = now;
            ExpiresAt = Earlier(now + lifetimes.Idle, LatestEndAt);
            return new RefreshOutcome.Renewed(next);
        }

        if (!presented.Hash.Matches(PreviousTokenHash) || now - RotatedAt > ReplacedTokenGrace)
        {
            return new RefreshOutcome.Reused();
        }

        // Only ever the session's current token: any other one would sign the browser out at its next renewal.
        return new RefreshOutcome.JustReplaced(next.Hash.Matches(TokenHash) ? next : null);
    }

    private static DateTime Earlier(DateTime first, DateTime second) => first < second ? first : second;
}
