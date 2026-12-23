using System.Buffers.Text;
using System.Security.Cryptography;

namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// The secret a browser trades for a new access token (ADR 0009): <c>ele_rt_</c> and 32 bytes in base64url.
/// The first 16 bytes are the family, random and the same through all renewals of a session. So a token that was
/// replaced long ago still says which session it belongs to (RFC 9700, 4.14.2), and nobody who has not held a
/// token of that session can name its family. The other 16 are the secret and change with every renewal: random
/// at sign-in, and after that made from the token before it with the server's <see cref="RenewalKey"/>.
/// </summary>
public sealed class RefreshToken
{
    public const string Prefix = "ele_rt_";

    /// <summary>The prefix and 43 base64url characters.</summary>
    public const int Length = 50;

    private const int FamilyByteCount = 16;
    private const int SecretByteCount = 16;

    private readonly byte[] _family;

    private RefreshToken(string value, byte[] family)
    {
        Value = value;
        _family = family;
        Hash = SecretHash.Of(value);
        FamilyHash = SecretHash.Of(family);
    }

    /// <summary>The raw token. It goes to the browser once and is never stored or logged.</summary>
    public string Value { get; }

    public SecretHash Hash { get; }

    /// <summary>Hash of the part all tokens of one session share.</summary>
    public SecretHash FamilyHash { get; }

    /// <summary>The first token of a new session.</summary>
    public static RefreshToken NewFamily() =>
        Create(RandomNumberGenerator.GetBytes(FamilyByteCount), RandomNumberGenerator.GetBytes(SecretByteCount));

    /// <summary>
    /// The token that replaces this one: same family, new secret. It is the same one every time, so it can be
    /// sent again when the answer that carried it was lost.
    /// </summary>
    public RefreshToken Next(RenewalKey key) => Create(_family, key.Sign(Value)[..SecretByteCount]);

    /// <summary>Reads what a browser sent; null for anything that does not have the shape of a refresh token.</summary>
    public static RefreshToken? Parse(string? value)
    {
        if (value is not { Length: Length } || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var encoded = value.AsSpan(Prefix.Length);
        return Base64Url.IsValid(encoded, out var byteCount) && byteCount == FamilyByteCount + SecretByteCount
            ? new RefreshToken(value, Base64Url.DecodeFromChars(encoded)[..FamilyByteCount])
            : null;
    }

    /// <summary>Only the prefix, so the token cannot end up in a log line or an exception message.</summary>
    public override string ToString() => Prefix + "…";

    private static RefreshToken Create(byte[] family, byte[] secret) =>
        new(Prefix + Base64Url.EncodeToString([.. family, .. secret]), family);
}
