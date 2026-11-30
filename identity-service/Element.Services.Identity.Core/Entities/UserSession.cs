using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Element.Services.Identity.Core.Entities;

/// <summary>What presenting a refresh token to its session means.</summary>
public enum RefreshTokenStanding
{
    /// <summary>The session's current token: the session is renewed and the token replaced.</summary>
    Current,

    /// <summary>
    /// The token this session replaced a moment ago. Two tabs asked at once, or the answer to the first
    /// request was lost; the caller gets a new access token and the session is left as it is.
    /// </summary>
    JustReplaced,

    /// <summary>
    /// A token that was replaced longer ago. Whoever holds the current one and whoever sent this one are not
    /// the same browser, so the session is ended (ADR 0009).
    /// </summary>
    Reused,
}

/// <summary>
/// One sign-in of the web app (ADR 0009). The browser holds the refresh token in an httpOnly cookie and
/// trades it for a new one each time its access token runs out; only the SHA-256 of the current token and
/// of the one before it are stored. A row exists while the session is open: signing out, a new password,
/// deleting the account and a reused token all delete it.
/// </summary>
public class UserSession
{
    /// <summary>Every raw refresh token starts with this prefix, followed by 32 random bytes in base64url.</summary>
    public const string RawTokenPrefix = "ele_rt_";

    /// <summary>Length of a raw refresh token: the prefix and 43 base64url characters.</summary>
    public const int RawTokenLength = 50;

    /// <summary>
    /// An account keeps at most this many open sessions; signing in once more ends the one used longest ago.
    /// Without a cap a script that signs in every minute would leave a row behind each time.
    /// </summary>
    public const int MaxOpenPerAccount = 20;

    /// <summary>
    /// For this long after a token was replaced, presenting it again counts as the same browser asking twice
    /// and not as theft. Long enough for two tabs that woke up together, short enough to be useless to
    /// someone who copied the token earlier.
    /// </summary>
    public static readonly TimeSpan ReplacedTokenGrace = TimeSpan.FromSeconds(10);

    private const int RandomByteCount = 32;

    // EF Core materialises rows through this constructor.
    private UserSession()
    {
    }

    /// <summary>The session id. Access tokens carry it as the <c>session_id</c> claim.</summary>
    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>SHA-256 of the refresh token the browser holds now.</summary>
    public string TokenHash { get; private set; } = string.Empty;

    /// <summary>SHA-256 of the token <see cref="TokenHash"/> replaced; null until the first renewal.</summary>
    public string? PreviousTokenHash { get; private set; }

    /// <summary>When the user signed in.</summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>When the current token was issued: the sign-in or the last renewal.</summary>
    public DateTime RotatedAt { get; private set; }

    /// <summary>The session ends here unless it is renewed first; every renewal moves it forward.</summary>
    public DateTime ExpiresAt { get; private set; }

    /// <summary>No renewal moves <see cref="ExpiresAt"/> past this: after it the user signs in again.</summary>
    public DateTime LatestEndAt { get; private set; }

    /// <summary>
    /// Opens a session at sign-in. Returns the raw refresh token (sent to the browser once, never stored) and
    /// the row to store. The session ends after <paramref name="idleLifetime"/> without a renewal and, however
    /// often it is renewed, <paramref name="longestLifetime"/> after the sign-in.
    /// </summary>
    public static (string RawToken, UserSession Session) Start(
        Guid userId, DateTime now, TimeSpan idleLifetime, TimeSpan longestLifetime)
    {
        var rawToken = NewRawToken();
        var latestEndAt = now + longestLifetime;
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = Hash(rawToken),
            CreatedAt = now,
            RotatedAt = now,
            ExpiresAt = Earlier(now + idleLifetime, latestEndAt),
            LatestEndAt = latestEndAt,
        };
        return (rawToken, session);
    }

    /// <summary>Lowercase hex SHA-256 of a raw refresh token; the only form that is stored or looked up.</summary>
    public static string Hash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();

    /// <summary>True for a string that has the shape of a raw refresh token; anything else is not looked up.</summary>
    public static bool LooksLikeRawToken(string? value) =>
        value is { Length: RawTokenLength } && value.StartsWith(RawTokenPrefix, StringComparison.Ordinal);

    /// <summary>True until the session's time is up.</summary>
    public bool IsOpen(DateTime now) => now < ExpiresAt;

    /// <summary>
    /// Says what a token with this hash is to the session. Only ask for a session that was found by this
    /// hash: a hash that is neither the current nor the previous one is reported as <see cref="RefreshTokenStanding.Reused"/>.
    /// </summary>
    public RefreshTokenStanding StandingOf(string tokenHash, DateTime now)
    {
        if (FixedTimeEquals(tokenHash, TokenHash))
        {
            return RefreshTokenStanding.Current;
        }

        return PreviousTokenHash is not null
            && FixedTimeEquals(tokenHash, PreviousTokenHash)
            && now - RotatedAt <= ReplacedTokenGrace
            ? RefreshTokenStanding.JustReplaced
            : RefreshTokenStanding.Reused;
    }

    /// <summary>
    /// Replaces the refresh token and moves the end of the session forward by <paramref name="idleLifetime"/>,
    /// never past <see cref="LatestEndAt"/>. Returns the new raw token.
    /// </summary>
    public string Renew(DateTime now, TimeSpan idleLifetime)
    {
        var rawToken = NewRawToken();
        PreviousTokenHash = TokenHash;
        TokenHash = Hash(rawToken);
        RotatedAt = now;
        ExpiresAt = Earlier(now + idleLifetime, LatestEndAt);
        return rawToken;
    }

    private static string NewRawToken() =>
        RawTokenPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomByteCount));

    private static DateTime Earlier(DateTime first, DateTime second) => first < second ? first : second;

    private static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(left), Encoding.ASCII.GetBytes(right));
}
