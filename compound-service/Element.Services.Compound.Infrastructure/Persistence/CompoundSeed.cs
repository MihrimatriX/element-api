using System.Text.Json;
using Element.Services.Compound.Infrastructure.Entities;

namespace Element.Services.Compound.Infrastructure.Persistence;

/// <summary>
/// The products a compound database starts with: the rows of compounds.json plus one "elemental-xx" gram preparation
/// per element. Blanks in the file are filled with safe defaults, so every row keeps the rules of the table.
/// </summary>
public static class CompoundSeed
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    // English and Turkish names used for the generated "elemental-xx" preparations.
    private static readonly Dictionary<string, (string En, string Tr)> ElementNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["H"] = ("Hydrogen", "Hidrojen"),
        ["He"] = ("Helium", "Helyum"),
        ["Li"] = ("Lithium", "Lityum"),
        ["Be"] = ("Beryllium", "Berilyum"),
        ["B"] = ("Boron", "Bor"),
        ["C"] = ("Carbon", "Karbon"),
        ["N"] = ("Nitrogen", "Azot"),
        ["O"] = ("Oxygen", "Oksijen"),
        ["F"] = ("Fluorine", "Flor"),
        ["Ne"] = ("Neon", "Neon"),
        ["Na"] = ("Sodium", "Sodyum"),
        ["Mg"] = ("Magnesium", "Magnezyum"),
        ["Al"] = ("Aluminium", "Alüminyum"),
        ["Si"] = ("Silicon", "Silisyum"),
        ["P"] = ("Phosphorus", "Fosfor"),
        ["S"] = ("Sulfur", "Kükürt"),
        ["Cl"] = ("Chlorine", "Klor"),
        ["Ar"] = ("Argon", "Argon"),
        ["K"] = ("Potassium", "Potasyum"),
        ["Ca"] = ("Calcium", "Kalsiyum"),
        ["Sc"] = ("Scandium", "Skandiyum"),
        ["Ti"] = ("Titanium", "Titanyum"),
        ["V"] = ("Vanadium", "Vanadyum"),
        ["Cr"] = ("Chromium", "Krom"),
        ["Mn"] = ("Manganese", "Manganez"),
        ["Fe"] = ("Iron", "Demir"),
        ["Co"] = ("Cobalt", "Kobalt"),
        ["Ni"] = ("Nickel", "Nikel"),
        ["Cu"] = ("Copper", "Bakır"),
        ["Zn"] = ("Zinc", "Çinko"),
        ["Ga"] = ("Gallium", "Galyum"),
        ["Ge"] = ("Germanium", "Germanyum"),
        ["As"] = ("Arsenic", "Arsenik"),
        ["Se"] = ("Selenium", "Selenyum"),
        ["Br"] = ("Bromine", "Brom"),
        ["Kr"] = ("Krypton", "Kripton"),
        ["Rb"] = ("Rubidium", "Rubidyum"),
        ["Sr"] = ("Strontium", "Stronsiyum"),
        ["Y"] = ("Yttrium", "İtriyum"),
        ["Zr"] = ("Zirconium", "Zirkonyum"),
        ["Nb"] = ("Niobium", "Niyobyum"),
        ["Mo"] = ("Molybdenum", "Molibden"),
        ["Tc"] = ("Technetium", "Teknesyum"),
        ["Ru"] = ("Ruthenium", "Rutenyum"),
        ["Rh"] = ("Rhodium", "Rodyum"),
        ["Pd"] = ("Palladium", "Paladyum"),
        ["Ag"] = ("Silver", "Gümüş"),
        ["Cd"] = ("Cadmium", "Kadmiyum"),
        ["In"] = ("Indium", "İndiyum"),
        ["Sn"] = ("Tin", "Kalay"),
        ["Sb"] = ("Antimony", "Antimon"),
        ["Te"] = ("Tellurium", "Tellür"),
        ["I"] = ("Iodine", "İyot"),
        ["Xe"] = ("Xenon", "Ksenon"),
        ["Cs"] = ("Cesium", "Sezyum"),
        ["Ba"] = ("Barium", "Baryum"),
        ["La"] = ("Lanthanum", "Lantan"),
        ["Ce"] = ("Cerium", "Seryum"),
        ["Pr"] = ("Praseodymium", "Praseodim"),
        ["Nd"] = ("Neodymium", "Neodim"),
        ["Pm"] = ("Promethium", "Prometyum"),
        ["Sm"] = ("Samarium", "Samaryum"),
        ["Eu"] = ("Europium", "Evropiyum"),
        ["Gd"] = ("Gadolinium", "Gadolinyum"),
        ["Tb"] = ("Terbium", "Terbiyum"),
        ["Dy"] = ("Dysprosium", "Disprozyum"),
        ["Ho"] = ("Holmium", "Holmiyum"),
        ["Er"] = ("Erbium", "Erbiyum"),
        ["Tm"] = ("Thulium", "Tulyum"),
        ["Yb"] = ("Ytterbium", "İterbiyum"),
        ["Lu"] = ("Lutetium", "Lütesyum"),
        ["Hf"] = ("Hafnium", "Hafniyum"),
        ["Ta"] = ("Tantalum", "Tantal"),
        ["W"] = ("Tungsten", "Tungsten"),
        ["Re"] = ("Rhenium", "Renyum"),
        ["Os"] = ("Osmium", "Osmiyum"),
        ["Ir"] = ("Iridium", "İridyum"),
        ["Pt"] = ("Platinum", "Platin"),
        ["Au"] = ("Gold", "Altın"),
        ["Hg"] = ("Mercury", "Cıva"),
        ["Tl"] = ("Thallium", "Talyum"),
        ["Pb"] = ("Lead", "Kurşun"),
        ["Bi"] = ("Bismuth", "Bizmut"),
        ["Po"] = ("Polonium", "Polonyum"),
        ["At"] = ("Astatine", "Astatin"),
        ["Rn"] = ("Radon", "Radon"),
        ["Fr"] = ("Francium", "Fransiyum"),
        ["Ra"] = ("Radium", "Radyum"),
        ["Ac"] = ("Actinium", "Aktinyum"),
        ["Th"] = ("Thorium", "Toryum"),
        ["Pa"] = ("Protactinium", "Protaktinyum"),
        ["U"] = ("Uranium", "Uranyum"),
        ["Np"] = ("Neptunium", "Neptünyum"),
        ["Pu"] = ("Plutonium", "Plütonyum"),
        ["Am"] = ("Americium", "Amerikyum"),
        ["Cm"] = ("Curium", "Küriyum"),
        ["Bk"] = ("Berkelium", "Berkelyum"),
        ["Cf"] = ("Californium", "Kaliforniyum"),
        ["Es"] = ("Einsteinium", "Aynştaynyum"),
        ["Fm"] = ("Fermium", "Fermiyum"),
        ["Md"] = ("Mendelevium", "Mendelevyum"),
        ["No"] = ("Nobelium", "Nobelyum"),
        ["Lr"] = ("Lawrencium", "Lavrenciyum"),
        ["Rf"] = ("Rutherfordium", "Rutherfordyum"),
        ["Db"] = ("Dubnium", "Dubniyum"),
        ["Sg"] = ("Seaborgium", "Seaborgiyum"),
        ["Bh"] = ("Bohrium", "Bohriyum"),
        ["Hs"] = ("Hassium", "Hassiyum"),
        ["Mt"] = ("Meitnerium", "Meitneriyum"),
        ["Ds"] = ("Darmstadtium", "Darmstadtiyum"),
        ["Rg"] = ("Roentgenium", "Röntgenyum"),
        ["Cn"] = ("Copernicium", "Kopernikyum"),
        ["Nh"] = ("Nihonium", "Nihonyum"),
        ["Fl"] = ("Flerovium", "Flerovyum"),
        ["Mc"] = ("Moscovium", "Moskovyum"),
        ["Lv"] = ("Livermorium", "Livermoryum"),
        ["Ts"] = ("Tennessine", "Tennessin"),
        ["Og"] = ("Oganesson", "Oganesson")
    };

    /// <summary>
    /// The products for the text of compounds.json. Rows without symbol or slug are skipped, and the first row wins
    /// on a duplicate slug, also over the generated preparations.
    /// </summary>
    public static IReadOnlyList<ChemicalCompound> Read(string json)
    {
        var fromFile = (JsonSerializer.Deserialize<List<SeedRow>>(json, Json) ?? [])
            .Where(row => !string.IsNullOrWhiteSpace(row.ElementSymbol) && !string.IsNullOrWhiteSpace(row.Slug))
            .Select(FromSeedRow);

        return fromFile
            .Concat(ElementNames.Select(element => ElementalPreparation(element.Key, element.Value.En, element.Value.Tr)))
            .DistinctBy(compound => compound.Slug)
            .ToList();
    }

    private static ChemicalCompound FromSeedRow(SeedRow row)
    {
        var symbol = row.ElementSymbol!.Trim();
        var slug = row.Slug!.Trim().ToLowerInvariant();
        var name = TextOr(row.Name, slug);

        return new ChemicalCompound
        {
            Id = Guid.NewGuid(),
            Slug = slug,
            Formula = TextOr(row.Formula, symbol),
            Name = name,
            NameTr = TextOr(row.NameTr, name),
            Kind = CompoundKinds.Parse(row.Kind),
            ElementSymbol = symbol,
            GramsPerUnit = row.GramsPerUnit > 0 ? row.GramsPerUnit : 1,
            PriceMult = row.PriceMult > 0 ? row.PriceMult : 1,
            Summary = TextOr(row.Summary, ""),
            ImageUrl = string.IsNullOrWhiteSpace(row.ImageUrl) ? NullIfBlank(row.ImageHint) : row.ImageUrl.Trim()
        };
    }

    /// <summary>One gram of the pure element as a simulated product.</summary>
    private static ChemicalCompound ElementalPreparation(string symbol, string englishName, string turkishName) => new()
    {
        Id = Guid.NewGuid(),
        Slug = $"elemental-{symbol.ToLowerInvariant()}",
        Formula = symbol,
        Name = $"{englishName} (elemental gram)",
        NameTr = $"{turkishName} (saf gram)",
        Kind = CompoundKinds.Preparation,
        ElementSymbol = symbol,
        GramsPerUnit = 1,
        PriceMult = 1,
        Summary = "Saf elementin gram bazında simülasyon ürünü. Fiziksel satış veya teslimat yapılmaz."
    };

    private static string TextOr(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Shape of one row in compounds.json. Any text can be missing.</summary>
    private sealed record SeedRow(
        string? ElementSymbol,
        string? Slug,
        string? Formula,
        string? Name,
        string? NameTr,
        string? Kind,
        decimal GramsPerUnit,
        decimal PriceMult,
        string? Summary,
        string? ImageUrl,
        string? ImageHint);
}
