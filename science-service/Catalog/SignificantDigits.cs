using System.Globalization;

namespace Element.Science.Catalog;

/// <summary>Rounding of computed numbers.</summary>
public static class SignificantDigits
{
    /// <summary>
    /// Ten significant digits: more than any value in the snapshot and the nine of the Avogadro constant have,
    /// few enough to drop the noise of binary fractions (0.30000000000000004).
    /// </summary>
    public static double Round(double value) =>
        double.Parse(value.ToString("G10", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
