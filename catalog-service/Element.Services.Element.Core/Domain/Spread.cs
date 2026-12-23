namespace Element.Services.Element.Core.Domain;

/// <summary>
/// The house's half-spread: how far the bid lies under the last price and the ask above it, as a fraction
/// (0.008 = 0.8%). Always more than 0 and less than 1. At 1 or more the bid would be zero or negative and a
/// customer would pay for selling.
/// </summary>
public readonly record struct Spread
{
    /// <summary>The spread used when the configuration gives no positive one (0.8%).</summary>
    public static readonly Spread Default = new(0.008m);

    private readonly decimal _fraction;

    private Spread(decimal fraction) => _fraction = fraction;

    /// <summary>The spread as a fraction of the last price.</summary>
    public decimal Fraction => _fraction > 0 ? _fraction : Default._fraction;

    /// <summary>
    /// The spread for a configured value: zero or a negative value means "not configured" and gives
    /// <see cref="Default"/>; 1 or more is a mistake that must stop the start, not reach a customer.
    /// </summary>
    public static Spread FromSetting(decimal configured)
    {
        if (configured >= 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(configured), configured, "The market spread is a fraction of the price and must be below 1 (0.008 is 0.8%).");
        }

        return configured > 0 ? new Spread(configured) : Default;
    }
}
