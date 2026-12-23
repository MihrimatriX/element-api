using System.Security.Cryptography;
using System.Text;

namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// The server's part in making the token that replaces a refresh token (<see cref="RefreshToken.Next"/>). With it
/// the same token always leads to the same successor, so a browser that lost an answer can ask again and nothing
/// readable has to be stored; without it nobody who holds an old token can work out a later one.
/// </summary>
public sealed class RenewalKey
{
    private const int KeyByteCount = 32;

    // Names the one thing this key is for. Anything else made from the same server secret gets a label of its
    // own, so that no two purposes ever share a key (RFC 5869, 3.2). Changing it only means that a renewal
    // whose answer was lost during the rollout is answered without a new refresh token.
    private static readonly byte[] Purpose = "element-identity: successor of a refresh token, v1"u8.ToArray();

    private readonly byte[] _key;

    private RenewalKey(byte[] key) => _key = key;

    /// <summary>Derives the key (HKDF-SHA256) from the secret all replicas already share.</summary>
    public static RenewalKey DerivedFrom(string serverSecret) =>
        new(HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(serverSecret), KeyByteCount, info: Purpose));

    /// <summary>HMAC-SHA256 of a raw refresh token: 32 bytes that look random to whoever does not have the key.</summary>
    internal byte[] Sign(string rawToken) => HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(rawToken));
}
