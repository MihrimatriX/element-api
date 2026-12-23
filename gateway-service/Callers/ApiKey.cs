using System.Security.Cryptography;
using System.Text;

namespace Element.Gateway.Callers;

/// <summary>
/// An API key in the form identity-service issues: <c>ele_live_</c> and 32 more characters. An instance always
/// has that form; whether the key belongs to anybody is a separate question (<see cref="ApiKeyAuthenticator"/>).
/// </summary>
public sealed record ApiKey
{
    private const string LivePrefix = "ele_live_";
    private const int Length = 41;

    private ApiKey(string raw)
    {
        Raw = raw;
        Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    /// <summary>The secret itself. Only identity-service is ever sent it.</summary>
    public string Raw { get; }

    /// <summary>SHA-256 of the key in lowercase hex: what Redis and identity-service's table know it by.</summary>
    public string Hash { get; }

    /// <summary>The key a caller presented, or null when it does not have the form of one.</summary>
    public static ApiKey? Parse(string presented) =>
        presented.Length == Length && presented.StartsWith(LivePrefix, StringComparison.Ordinal)
            ? new ApiKey(presented)
            : null;

    /// <summary>Never the key, so that a log line or an exception message cannot carry it.</summary>
    public override string ToString() => $"{LivePrefix}***";
}
