using System.Security.Cryptography;
using System.Text;

namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// SHA-256 of a secret this service hands out (an API key, a refresh token), as lowercase hex. It is the only
/// form of such a secret that is stored, looked up or named to the gateway; a method that takes a
/// <see cref="SecretHash"/> cannot be given the secret itself by mistake.
/// </summary>
public sealed record SecretHash
{
    private SecretHash(string value) => Value = value;

    /// <summary>64 lowercase hex characters: the column value, and the name the gateway's Redis entry goes by.</summary>
    public string Value { get; }

    /// <summary>The hash of a raw secret.</summary>
    public static SecretHash Of(string secret) => Of(Encoding.UTF8.GetBytes(secret));

    /// <summary>The hash of raw secret bytes.</summary>
    public static SecretHash Of(ReadOnlySpan<byte> secret) => new(Convert.ToHexStringLower(SHA256.HashData(secret)));

    /// <summary>A hash read back from the database.</summary>
    public static SecretHash FromStored(string value) => new(value);

    /// <summary>
    /// Equality in constant time, for deciding what a presented secret is worth. (Finding a row by its hash
    /// uses the ordinary equality; an attacker cannot steer a hash byte by byte.)
    /// </summary>
    public bool Matches(SecretHash? other) =>
        other is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Value), Encoding.ASCII.GetBytes(other.Value));

    public override string ToString() => Value;
}
