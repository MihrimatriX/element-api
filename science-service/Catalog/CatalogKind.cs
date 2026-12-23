namespace Element.Science.Catalog;

/// <summary>Everything that differs between the two catalogues: how a record is named, which filters and numbers it has, what a summary shows.</summary>
public sealed class CatalogKind
{
    /// <summary>Plural name, as in the URL.</summary>
    public required string Name { get; init; }

    /// <summary>The short text key: symbol or slug.</summary>
    public required string NaturalKey { get; init; }

    /// <summary>Path of the number that also names a record: atomic number or PubChem CID.</summary>
    public required string NumericKeyPath { get; init; }

    /// <summary>What a caller can use as an identifier, for error messages.</summary>
    public required string IdentifierHint { get; init; }

    /// <summary>List filters that only this catalogue has.</summary>
    public required string[] Filters { get; init; }

    /// <summary>Numbers a record can have.</summary>
    public required NumericProperty[] Properties { get; init; }

    /// <summary>Paths of view=summary.</summary>
    public required string[] SummaryPaths { get; init; }

    /// <summary>The 118 elements.</summary>
    public static readonly CatalogKind Elements = new()
    {
        Name = "elements",
        NaturalKey = "symbol",
        NumericKeyPath = "atomic_number",
        IdentifierHint = "a symbol (fe), atomic number (26) or id (fe-26)",
        Filters = Classification.Dimensions,
        Properties = NumericProperty.ForElements,
        SummaryPaths =
        [
            "id",
            "atomic_number",
            "symbol",
            "names",
            "classification",
            "layout",
            "atomic_properties.atomic_mass",
            "atomic_properties.electron_configuration.short",
            "atomic_properties.electronegativity.pauling",
            "thermodynamic_properties.standard_state",
            "thermodynamic_properties.melting_point",
            "thermodynamic_properties.boiling_point",
            "thermodynamic_properties.density_g_cm3",
            "history.discovered_year",
        ],
    };

    /// <summary>The scientific compounds.</summary>
    public static readonly CatalogKind Compounds = new()
    {
        Name = "compounds",
        NaturalKey = "slug",
        NumericKeyPath = "identifiers.pubchem_cid",
        IdentifierHint = "a slug (h2o) or PubChem CID (962)",
        Filters = ["contains", "made_of", "hazard"],
        Properties = NumericProperty.ForCompounds,
        SummaryPaths =
        [
            "id",
            "slug",
            "names",
            "identifiers.pubchem_cid",
            "molecular_properties.molecular_formula",
            "molecular_properties.molecular_weight_g_mol",
            "display_formula",
            "composition",
            "editorial.summary",
            "media",
        ],
    };
}
