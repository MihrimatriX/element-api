using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Element.Science.Chemistry;
using Element.Science.Tests.Chemistry;
using FluentAssertions;

namespace Element.Science.Tests;

/// <summary>What must hold for every record of the two snapshots. The refresh scripts fill them from public sources, so these are the rules a refresh can break.</summary>
public sealed partial class SnapshotDataTests
{
    /// <summary>Half a unit of the third decimal, which the compound records are rounded to.</summary>
    private const double MolarMassTolerance = 0.00051;

    private static readonly IReadOnlyList<JsonObject> Elements = Snapshots.Elements.Records;
    private static readonly IReadOnlyList<JsonObject> Compounds = Snapshots.Compounds.Records;

    private static readonly string[] GhsLists = ["hazard_codes", "precautionary_codes", "signal_words", "pictograms"];

    /// <summary>deploy/data/source-licenses.json: the licence of every source, the sources the records must not quote, and those among them whose GHS codes we take.</summary>
    private static readonly JsonNode Licenses = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source-licenses.json")))!;
    private static readonly string[] NotQuoted = Names("not_quoted");
    private static readonly string[] GhsCodesFrom = Names("ghs_codes_from");

    [Fact]
    public void A_missing_value_is_null_and_never_an_empty_or_placeholder_text()
    {
        var bad = Elements.Concat(Compounds).SelectMany(record => Texts(record).Where(text => Placeholder().IsMatch(text.Value)).Select(text => $"{text.Path}: '{text.Value}'")).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void Every_formula_of_a_compound_has_the_atoms_of_its_composition()
    {
        var bad = Compounds.SelectMany(compound => new[] { compound["display_formula"], compound["molecular_properties"]!["molecular_formula"] }
            .Where(formula => Hill(Parse(Text(formula)!).Atoms) != Hill(Composition(compound)))
            .Select(formula => $"{Slug(compound)}: {formula}")).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void The_molar_mass_of_a_compound_is_the_sum_of_our_atomic_masses()
    {
        var bad = Compounds.Select(compound => (
                Slug: Slug(compound),
                Stored: compound["molecular_properties"]!["molecular_weight_g_mol"]!.GetValue<double>(),
                Computed: new MolarMass(Parse(Text(compound["display_formula"])!), Snapshots.Data.ChemicalElements).GramsPerMole))
            .Where(mass => Math.Abs(mass.Stored - mass.Computed) > MolarMassTolerance).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void A_compound_has_at_most_one_CAS_number_and_its_check_digit_is_right()
    {
        var bad = Compounds.Select(compound => (Slug: Slug(compound), Cas: compound["identifiers"]!["cas"]!.AsArray().Select(Text).ToArray()))
            .Where(compound => compound.Cas.Length > 1 || !compound.Cas.All(IsCasNumber!))
            .Select(compound => $"{compound.Slug}: {string.Join(", ", compound.Cas)}").ToArray();

        bad.Should().BeEmpty();
    }

    [Theory]
    [InlineData("h2o", "7732-18-5")]
    [InlineData("nacl", "7647-14-5")]
    [InlineData("ccl4", "56-23-5")]
    [InlineData("fe3o4", "1317-61-9")]
    [InlineData("aspirin", "50-78-2")]
    public void The_CAS_number_is_the_compounds_own(string slug, string cas) =>
        Text(Compounds.Single(compound => Slug(compound) == slug)["identifiers"]!["cas"]!.AsArray().Single()).Should().Be(cas);

    [Fact]
    public void The_InChI_of_a_compound_has_the_atoms_of_its_composition()
    {
        var withInChI = Compounds.Where(compound => compound["identifiers"]!["inchi"] is not null).ToArray();

        withInChI.Should().HaveCountGreaterThan(200);
        withInChI.Where(compound => Hill(InChIAtoms(Text(compound["identifiers"]!["inchi"])!)) != Hill(Composition(compound)))
            .Select(compound => $"{Slug(compound)}: {compound["identifiers"]!["inchi"]}").Should().BeEmpty();
    }

    [Fact]
    public void Every_compound_says_that_an_empty_hazard_list_is_not_proof_of_safety()
    {
        var bad = Compounds.Where(compound => !Text(compound["safety"]!["ghs"]!["note"])!.Contains("not that the substance is safe")).Select(Slug).ToArray();

        bad.Should().BeEmpty();
    }

    /// <summary>Only ECHA classifies these: this fails on purpose when its name leaves ghs_codes_from, because their hazards then disappear.</summary>
    [Theory]
    [InlineData("uo2", "H300", "H330")]
    [InlineData("so3", "H314", "H335")]
    public void A_dangerous_compound_lists_its_hazard_codes(string slug, params string[] codes)
    {
        var ghs = Compounds.Single(compound => Slug(compound) == slug)["safety"]!["ghs"]!;

        ghs["hazard_codes"]!.AsArray().Select(Text).Should().Contain(codes);
        ghs["signal_words"]!.AsArray().Select(Text).Should().Contain("Danger");
        ghs["pictograms"]!.AsArray().Should().NotBeEmpty();
    }

    /// <summary>Whoever passes the data on has to see what only a source with a non-commercial licence reports.</summary>
    [Fact]
    public void GHS_entries_that_only_a_non_commercial_source_reports_are_marked()
    {
        var bad = Compounds.Where(compound =>
        {
            var ghs = compound["safety"]!["ghs"]!;
            var free = Citations(ghs["sources"]).Select(source => Text(Licenses["sources"]![source]!["commercial_use"]) != "no").Distinct().ToArray();
            return GhsLists.Any(list =>
            {
                var all = ghs[list]!.AsArray().Select(Text).ToArray();
                var marked = ghs["non_commercial"]?[list]?.AsArray().Select(Text).ToArray();
                return marked is null || marked.Except(all).Any() || free switch
                {
                    [true] or [] => marked.Length > 0,
                    [false] => marked.Length != all.Length,
                    _ => false
                };
            });
        }).Select(Slug).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void Hazard_codes_have_the_GHS_format_and_name_their_source()
    {
        var bad = Compounds.Where(compound =>
        {
            var ghs = compound["safety"]!["ghs"]!;
            var codes = ghs["hazard_codes"]!.AsArray();
            return codes.Any(code => !HazardCode().IsMatch(Text(code)!)) || (codes.Count > 0 && ghs["sources"]!.AsArray().Count == 0);
        }).Select(Slug).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void Provenance_credits_a_source_only_with_fields_that_have_a_value()
    {
        var bad = Compounds.SelectMany(compound => compound["provenance"]!["sources"]!.AsArray()
            .SelectMany(source => source!["fields"]!.AsArray())
            .Where(field => !HasValue(Text(field)!.Split('.').Aggregate<string, JsonNode?>(compound, (node, key) => node?[key])))
            .Select(field => $"{Slug(compound)}: {field}")).ToArray();

        bad.Should().BeEmpty();
    }

    /// <summary>Statements stay free wherever somebody takes the data, so one whose licence forbids commercial use has no place in a record (deploy/scientific-catalog.md). GHS codes are the named exception.</summary>
    [Fact]
    public void No_record_quotes_a_source_that_excludes_commercial_use()
    {
        var bad = Compounds.SelectMany(compound => Citations(compound["safety"]!["ghs"]).Except(GhsCodesFrom).Concat(QuotedSources(compound, exceptGhs: true)).Intersect(NotQuoted)
            .Select(source => $"{Slug(compound)}: {source}")).ToList();
        // The text of the two modulus cells is the only thing an element record copies as it stands, and it is the RSC's.
        if (NotQuoted.Contains("Royal Society of Chemistry"))
            bad.AddRange(Elements.SelectMany(element => new[] { "youngs_modulus_reported", "shear_modulus_reported" }
                .Where(field => element["mechanical_properties"]![field] is not null).Select(field => $"{element["symbol"]}: {field}")));

        bad.Should().BeEmpty();
    }

    [Fact]
    public void Every_compound_credits_exactly_the_sources_it_quotes_with_their_licence()
    {
        var bad = Compounds.Where(compound =>
        {
            var credits = compound["provenance"]!["quoted_sources"]!.AsArray();
            return !credits.Select(credit => Text(credit!["name"])).Order().SequenceEqual(QuotedSources(compound).Order())
                || credits.Any(credit => new[] { "license", "license_url", "commercial_use" }
                    .Any(key => Text(credit![key]) is not { } value || value != Text(Licenses["sources"]![Text(credit["name"])!]?[key])));
        }).Select(Slug).ToArray();

        bad.Should().BeEmpty();
    }

    [Fact]
    public void Every_source_of_a_record_states_its_licence()
    {
        var known = Licenses["sources"]!.AsObject().Select(source => source.Value!).ToLookup(source => Text(source["license"]), source => Text(source["license_url"]));
        var bad = Elements.Concat(Compounds)
            .SelectMany(record => record["provenance"]!["sources"]!.AsArray().Select(source => (Record: Text(record["slug"]) ?? Text(record["symbol"]), Source: source!)))
            .Where(item => Text(item.Source["license"]) is not { } license || !known[license].Contains(Text(item.Source["license_url"])))
            .Select(item => $"{item.Record}: {item.Source["name"]}").ToArray();

        bad.Should().BeEmpty();
    }

    private static string[] Names(string list) => Licenses[list]?.AsArray().Select(name => Text(name)!).ToArray() ?? [];

    /// <summary>The sources whose statements are in the record: everything except the links to mechanism, metabolism and half-life.</summary>
    private static IEnumerable<string> QuotedSources(JsonObject compound, bool exceptGhs = false) =>
        Citations(compound["physical_properties"])
            .Concat(compound["safety"]!.AsObject().Where(part => !(exceptGhs && part.Key == "ghs")).SelectMany(part => Citations(part.Value)))
            .Concat(compound["bioactivity_and_pharmacology"]!["target_proteins"] is null ? [] : ["UniProt"]).Distinct();

    private static IEnumerable<string> Citations(JsonNode? node) => node switch
    {
        JsonObject record => record.SelectMany(property => property.Key switch
        {
            "source" => [Text(property.Value)!],
            _ => Citations(property.Value)
        }),
        JsonArray list => list.SelectMany(Citations),
        _ => []
    };

    private static string Slug(JsonObject compound) => Text(compound["slug"])!;

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    private static bool HasValue(JsonNode? node) => node switch
    {
        null => false,
        JsonArray list => list.Count > 0,
        JsonObject record => record.Any(property => HasValue(property.Value)),
        _ => true
    };

    private static IEnumerable<(string Path, string Value)> Texts(JsonNode? node) => node switch
    {
        JsonObject record => record.SelectMany(property => Texts(property.Value)),
        JsonArray list => list.SelectMany(Texts),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => [(value.GetPath(), value.GetValue<string>())],
        _ => []
    };

    private static ChemicalFormula Parse(string formula) => ChemicalFormula.Parse(formula, ChemicalFormulaTests.IsElement);

    private static Dictionary<string, long> Composition(JsonObject compound) =>
        compound["composition"]!.AsArray().ToDictionary(part => Text(part!["symbol"])!, part => part!["count"]!.GetValue<long>());

    private static string Hill(IReadOnlyDictionary<string, long> atoms) =>
        string.Concat(ChemicalFormula.HillOrder(atoms.Where(atom => atom.Value != 0).Select(atom => atom.Key)).Select(symbol => symbol + atoms[symbol]));

    /// <summary>
    /// The atoms of the formula layer, "2ClH.Mg" in InChI=1S/2ClH.Mg/h2*1H;/q;;+2/p-2, with the protons of the /p layer:
    /// InChI writes the salt of an acid as the acid and takes the protons away again.
    /// </summary>
    private static Dictionary<string, long> InChIAtoms(string inchi)
    {
        var layers = inchi.Split('/');
        var atoms = new Dictionary<string, long>();
        foreach (var part in layers[1].Split('.'))
        {
            var multiplier = LeadingNumber().Match(part).Value;
            foreach (var (symbol, count) in Parse(part[multiplier.Length..]).Atoms)
                atoms[symbol] = atoms.GetValueOrDefault(symbol) + count * (multiplier.Length == 0 ? 1 : int.Parse(multiplier, CultureInfo.InvariantCulture));
        }

        if (layers.FirstOrDefault(layer => layer.StartsWith('p')) is { } protons)
            atoms["H"] = atoms.GetValueOrDefault("H") + int.Parse(protons[1..], CultureInfo.InvariantCulture);
        return atoms;
    }

    /// <summary>The last digit is the sum of the others, each times its place from the right, modulo 10.</summary>
    private static bool IsCasNumber(string number)
    {
        if (!CasNumber().IsMatch(number)) return false;
        var digits = number.Where(char.IsAsciiDigit).Select(digit => digit - '0').Reverse().ToArray();
        return digits.Skip(1).Select((digit, i) => digit * (i + 1)).Sum() % 10 == digits[0];
    }

    [GeneratedRegex(@"^\s*$|^\s*((unknown( author)?)+|n/a|none|null|undefined|not (available|applicable|determined)|-+|\?+)\.?\s*$|Table#|&(#\d+|#x[0-9a-f]+|[a-z]+);", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^\d{2,7}-\d\d-\d$")]
    private static partial Regex CasNumber();

    [GeneratedRegex(@"^H[234]\d\d([A-Za-z]{1,2})?$")]
    private static partial Regex HazardCode();
}
