using Element.Science.Catalog;

namespace Element.Science.Chemistry;

/// <summary>What chemistry needs to know about an element. The mass is in u, which is also g/mol.</summary>
public sealed record ChemicalElement(int AtomicNumber, string Symbol, LocalName Names, decimal AtomicMass)
{
    /// <summary>
    /// False when the mass is that of one isotope. IUPAC gives no standard atomic weight to elements without a stable isotope,
    /// except Bi, Th, Pa and U, whose natural composition is known.
    /// </summary>
    public bool HasStandardAtomicWeight => AtomicNumber is not (43 or 61 or (>= 84 and <= 89) or > 92);
}
