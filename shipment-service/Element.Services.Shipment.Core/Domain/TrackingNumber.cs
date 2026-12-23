using System.Security.Cryptography;

namespace Element.Services.Shipment.Core.Domain;

/// <summary>
/// The number a customer follows a shipment with: "TRK-" and 16 uppercase hex digits, such as
/// TRK-0123456789ABCDEF. 64 random bits: nobody can guess another customer's number.
/// </summary>
public sealed record TrackingNumber
{
    private const string Prefix = "TRK-";
    private const int RandomBytes = 8;

    private TrackingNumber(string value) => Value = value;

    public string Value { get; }

    /// <summary>A new number.</summary>
    public static TrackingNumber Generate() =>
        new(Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(RandomBytes)));

    /// <summary>A number that was given out before. Taken as it is, so a change of format keeps the old ones valid.</summary>
    public static TrackingNumber Issued(string value) => new(value);

    public override string ToString() => Value;
}
