using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace Element.Science.Tests;

/// <summary>Wire contract of /api/v2/tools: JSON shape, status codes, caching, and how '+' in a query string is understood.</summary>
public sealed class ToolsEndpointTests(ScienceHostTests.ScienceFactory factory) : IClassFixture<ScienceHostTests.ScienceFactory>
{
    private const string MolarMass = "/api/v2/tools/molar-mass?formula=";
    private const string Balance = "/api/v2/tools/balance?equation=";

    [Fact]
    public async Task Molar_mass_reports_formula_composition_and_known_compounds()
    {
        var body = await GetJson(MolarMass + Uri.EscapeDataString("CuSO₄·5H₂O"));

        body.EnumerateObject().Select(property => property.Name).Should().Equal(
            "input", "formula", "hill_formula", "charge", "molar_mass_g_mol", "atom_count", "composition", "known_compounds", "note");
        body.GetProperty("input").GetString().Should().Be("CuSO₄·5H₂O");
        body.GetProperty("formula").GetString().Should().Be("CuSO4.5H2O");
        body.GetProperty("hill_formula").GetString().Should().Be("CuH10O9S");
        body.GetProperty("charge").GetInt32().Should().Be(0);
        body.GetProperty("molar_mass_g_mol").GetDouble().Should().BeApproximately(249.68, 0.02);
        body.GetProperty("atom_count").GetInt32().Should().Be(21);
        body.GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);

        var composition = body.GetProperty("composition").EnumerateArray().ToArray();
        composition.Select(part => part.GetProperty("symbol").GetString()).Should().Equal("Cu", "H", "O", "S");
        composition.Sum(part => part.GetProperty("mass_percent").GetDouble()).Should().BeApproximately(100, 0.001);
        composition.Sum(part => part.GetProperty("atom_percent").GetDouble()).Should().BeApproximately(100, 0.001);
        composition.Sum(part => part.GetProperty("mass_g_mol").GetDouble()).Should()
            .BeApproximately(body.GetProperty("molar_mass_g_mol").GetDouble(), 0.001);
        var copper = composition[0];
        copper.GetProperty("atomic_number").GetInt32().Should().Be(29);
        copper.GetProperty("names").GetProperty("tr").GetString().Should().Be("Bakır");
        copper.GetProperty("names").GetProperty("en").GetString().Should().Be("Copper");
        copper.GetProperty("count").GetInt32().Should().Be(1);
        copper.GetProperty("atomic_mass").GetDouble().Should().Be(63.546);
    }

    [Fact]
    public async Task Known_compounds_are_matched_by_composition_and_only_for_neutral_formulas()
    {
        var isomers = (await GetJson(MolarMass + "C2H6O")).GetProperty("known_compounds").EnumerateArray().ToArray();
        isomers.Should().Contain(compound => compound.GetProperty("slug").GetString() == "c2h5oh");
        foreach (var compound in isomers)
        {
            compound.GetProperty("names").GetProperty("tr").GetString().Should().NotBeNullOrEmpty();
            await GetJson(compound.GetProperty("href").GetString()!);
        }

        (await GetJson(MolarMass + "H2O2%5E-")).GetProperty("known_compounds").GetArrayLength().Should().Be(0);
        (await GetJson(MolarMass + "H2O2")).GetProperty("known_compounds").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Mass_and_moles_convert_both_ways()
    {
        var fromMass = (await GetJson(MolarMass + "H2O&mass_g=36.03")).GetProperty("conversion");
        fromMass.GetProperty("mass_g").GetDouble().Should().Be(36.03);
        fromMass.GetProperty("moles").GetDouble().Should().Be(2);
        fromMass.GetProperty("particles").GetDouble().Should().BeApproximately(1.204428e24, 1e18);

        var fromMoles = (await GetJson(MolarMass + "H2O&moles=0.5")).GetProperty("conversion");
        fromMoles.GetProperty("mass_g").GetDouble().Should().Be(9.0075);
        fromMoles.GetProperty("moles").GetDouble().Should().Be(0.5);
    }

    [Theory]
    [InlineData("H2O&moles=1", 18.015, 1, 6.02214076e23)] // the Avogadro constant itself, all nine digits of it
    [InlineData("H2O&moles=2.5", 45.0375, 2.5, 1.50553519e24)]
    [InlineData("Fe&mass_g=55.845", 55.845, 1, 6.02214076e23)]
    [InlineData("Fe&mass_g=1", 1, 0.01790670606, 1.078367044e22)]
    public async Task Conversions_keep_every_digit_of_the_avogadro_constant(string query, double mass, double moles, double particles)
    {
        var conversion = (await GetJson(MolarMass + query)).GetProperty("conversion");

        conversion.GetProperty("mass_g").GetDouble().Should().Be(mass);
        conversion.GetProperty("moles").GetDouble().Should().Be(moles);
        conversion.GetProperty("particles").GetDouble().Should().Be(particles);
    }

    [Fact]
    public async Task Masses_and_percentages_have_four_decimals()
    {
        var ethanol = await GetJson(MolarMass + "C2H5OH");

        // 2 x 12.011 + 6 x 1.008 + 15.999
        ethanol.GetProperty("molar_mass_g_mol").GetDouble().Should().Be(46.069);
        var carbon = ethanol.GetProperty("composition")[0];
        carbon.GetProperty("mass_g_mol").GetDouble().Should().Be(24.022);
        carbon.GetProperty("mass_percent").GetDouble().Should().Be(52.1435);
        carbon.GetProperty("atom_percent").GetDouble().Should().Be(22.2222);
    }

    [Theory]
    [InlineData("CuSO4.5H2O", "'4.5'")]
    [InlineData("CuSO₄.5H₂O", "'₄.5'")]
    [InlineData("H2.5O", "'2.5'")]
    [InlineData("CuSO4%C2%B75H2O", null)] // the raised dot cannot be a decimal point
    [InlineData("CuSO4*5H2O", null)]
    [InlineData("CuSO4%20.%205H2O", null)]
    [InlineData("MgO.CO2", null)]
    public async Task A_dot_between_two_digits_is_explained_in_the_note(string formula, string? digits)
    {
        var note = (await GetJson(MolarMass + formula)).GetProperty("note");

        if (digits == null)
            note.ValueKind.Should().Be(JsonValueKind.Null);
        else
            note.GetString().Should().Contain(digits).And.Contain("hydrate dot").And.Contain("not a decimal point");
    }

    [Fact]
    public async Task Notes_explain_ions_and_elements_without_a_standard_atomic_weight()
    {
        (await GetJson(MolarMass + "SO4%5E2-")).GetProperty("note").GetString().Should().Contain("electrons");
        (await GetJson(MolarMass + "TcO2")).GetProperty("note").GetString().Should().Contain("Tc-97");
        (await GetJson(MolarMass + "PoO2")).GetProperty("note").GetString().Should().Contain("Po-209"); // the first of the run 84 to 89
        (await GetJson(MolarMass + "Ac2O3")).GetProperty("note").GetString().Should().Contain("Ac-227"); // and the last
        (await GetJson(MolarMass + "ThO2")).GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);
        (await GetJson(MolarMass + "UO2")).GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);
        (await GetJson(MolarMass + "NpO2")).GetProperty("note").GetString().Should().Contain("Np-237");
        (await GetJson(MolarMass + "Bi2O3")).GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("/api/v2/tools/molar-mass", "formula is required")]
    [InlineData(MolarMass + "%20", "formula is required")]
    [InlineData(MolarMass + "NaXx", "Position 3: 'Xx' is not an element symbol")]
    [InlineData(MolarMass + "Ca(OH", "expected ')'")]
    [InlineData(MolarMass + "Cu1.8S", "Position 3: '1.8' looks like a decimal number")]
    [InlineData(MolarMass + "Ca(OH)1.5", "Position 7: '1.5' looks like a decimal number")]
    [InlineData(Balance + "Cu1.8S-%3ECu%2BS", "Position 3: '1.8' looks like a decimal number")]
    [InlineData(MolarMass + "H%F0%9F%98%80", "Position 2: found character U+D83D")]
    [InlineData(MolarMass + "H%00%FF", "Position 2: found character U+0000")]
    [InlineData(MolarMass + "H2O&formula=CO2&mass_g=1&mass_g=2", "mass_g must be a number greater than 0")]
    [InlineData(MolarMass + "H2O&mass_g=1&moles=1", "Send either mass_g or moles")]
    [InlineData(MolarMass + "H2O&mass_g=0", "mass_g must be a number greater than 0")]
    [InlineData(MolarMass + "H2O&mass_g=-1", "mass_g must be a number greater than 0")]
    [InlineData(MolarMass + "H2O&moles=NaN", "moles must be a number greater than 0")]
    [InlineData(MolarMass + "H2O&moles=1e400", "moles must be a number greater than 0")]
    [InlineData(MolarMass + "H2O&moles=1,5", "moles must be a number greater than 0")]
    [InlineData("/api/v2/tools/balance", "equation is required")]
    [InlineData(Balance + "Fe", "expected an arrow")]
    [InlineData(Balance + "Fe%20-%3E%20Xx", "Position 7: 'Xx' is not an element symbol")]
    public async Task Unusable_input_is_a_400_problem(string url, string detail)
    {
        var problem = await GetProblem(url, HttpStatusCode.BadRequest);

        problem.GetProperty("detail").GetString().Should().Contain(detail);
        problem.GetProperty("instance").GetString().Should().StartWith("/api/v2/tools/");
    }

    [Fact]
    public async Task Hostile_lengths_are_refused_quickly()
    {
        await GetProblem(MolarMass + new string('(', 5000), HttpStatusCode.BadRequest);
        await GetProblem(Balance + new string('H', 7000), HttpStatusCode.BadRequest);
        await GetProblem(Balance + string.Join("%2B", Enumerable.Repeat("H2", 150)) + "->H", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Balance_reports_both_sides_and_the_conserved_atoms()
    {
        var body = await GetJson(Balance + Uri.EscapeDataString("Fe + O2 -> Fe2O3"));

        body.EnumerateObject().Select(property => property.Name).Should().Equal(
            "input", "balanced", "already_balanced", "reactants", "products", "elements", "charge");
        body.GetProperty("input").GetString().Should().Be("Fe + O2 -> Fe2O3");
        body.GetProperty("balanced").GetString().Should().Be("4 Fe + 3 O2 -> 2 Fe2O3");
        body.GetProperty("already_balanced").GetBoolean().Should().BeFalse();
        body.GetProperty("reactants").GetRawText().Should().Be("""[{"formula":"Fe","coefficient":4},{"formula":"O2","coefficient":3}]""");
        body.GetProperty("products").GetRawText().Should().Be("""[{"formula":"Fe2O3","coefficient":2}]""");
        body.GetProperty("elements").GetRawText().Should().Be("""[{"symbol":"Fe","count":4},{"symbol":"O","count":6}]""");
        body.GetProperty("charge").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Balance_conserves_charge_and_keeps_state_labels_in_the_text()
    {
        var body = await GetJson(Balance + Uri.EscapeDataString("MnO4^-(aq) + Fe^2+(aq) + H+(aq) -> Mn^2+(aq) + Fe^3+(aq) + H2O(l)"));

        body.GetProperty("balanced").GetString().Should().Be("MnO4^-(aq) + 5 Fe^2+(aq) + 8 H+(aq) -> Mn^2+(aq) + 5 Fe^3+(aq) + 4 H2O(l)");
        body.GetProperty("reactants")[1].GetProperty("formula").GetString().Should().Be("Fe^2+");
        body.GetProperty("charge").GetInt32().Should().Be(17);

        // The balanced text is itself a valid, already balanced equation.
        var again = await GetJson(Balance + Uri.EscapeDataString(body.GetProperty("balanced").GetString()!));
        again.GetProperty("already_balanced").GetBoolean().Should().BeTrue();
        again.GetProperty("balanced").GetString().Should().Be(body.GetProperty("balanced").GetString());
    }

    [Theory]
    // Percent-encoded by encodeURIComponent, form-encoded by URLSearchParams, typed into a browser, typed without blanks.
    [InlineData("Fe%20%2B%20O2%20-%3E%20Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Fe+%2B+O2+-%3E+Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Fe%20+%20O2%20-%3E%20Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Fe+O2->Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Fe+O2=Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Fe+++O2+->+Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("Na%2B%20%2B%20Cl-%20-%3E%20NaCl", "Na+ + Cl- -> NaCl")]
    [InlineData("Na%2B+%2B+Cl-+-%3E+NaCl", "Na+ + Cl- -> NaCl")]
    [InlineData("Na+%20+%20Cl-%20-%3E%20NaCl", "Na+ + Cl- -> NaCl")]
    [InlineData("Na%2B%2BCl--%3ENaCl", "Na+ + Cl- -> NaCl")]
    [InlineData("Na%2B+Cl-->NaCl", "Na+ + Cl- -> NaCl")]
    [InlineData("Fe%2BO2%E2%9F%B6Fe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")] // ⟶
    [InlineData("N2O4%20%E2%86%94%20NO2", "N2O4 -> 2 NO2")] // ↔
    public async Task Plus_signs_survive_every_way_of_writing_the_url(string encoded, string balanced) =>
        (await GetJson(Balance + encoded)).GetProperty("balanced").GetString().Should().Be(balanced);

    [Fact]
    public async Task A_charge_lost_to_url_decoding_is_an_error_that_says_so()
    {
        // Without %20 the '+' of the ion cannot be told from a blank.
        (await GetProblem(Balance + "Na++Cl-->NaCl", HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("%2B");
        (await GetProblem(MolarMass + "NH4+", HttpStatusCode.BadRequest)).GetProperty("detail").GetString().Should().Contain("%2B");
        (await GetProblem(MolarMass + "Fe%5E3+", HttpStatusCode.BadRequest)).GetProperty("detail").GetString().Should().Contain("%2B");
        (await GetJson(MolarMass + "NH4%2B")).GetProperty("charge").GetInt32().Should().Be(1);
        (await GetJson(MolarMass + "H2O%20")).GetProperty("charge").GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData("Fe%20-%3E%20Cu", "Equation cannot be balanced", "Fe")]
    [InlineData("KMnO4%2BH2O2%2BH2SO4-%3EMnSO4%2BK2SO4%2BO2%2BH2O", "Equation has no unique solution", "leaves 2 independent solutions")]
    [InlineData("CO-%3ECO%2BCO2%2BO2", "Equation has no unique solution", "or no set at all in which every one is positive")] // two solutions, no mix of them is
    [InlineData("H2%2BH2%2BO2-%3EH2O", "Equation has no unique solution", "remove a species that is listed twice")]
    public async Task Equations_without_a_single_answer_are_a_422_problem(string encoded, string title, string detail)
    {
        var problem = await GetProblem(Balance + encoded, HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("title").GetString().Should().Be(title);
        problem.GetProperty("detail").GetString().Should().Contain(detail);
    }

    [Theory]
    [InlineData(MolarMass + "H2O")]
    [InlineData(Balance + "H2%2BO2-%3EH2O")]
    public async Task Answers_are_cacheable_and_support_head(string url)
    {
        var client = factory.CreateClient();
        var response = await client.GetAsync(url);
        response.Headers.CacheControl!.ToString().Should().Be("public, max-age=3600");
        response.Headers.ETag!.IsWeak.Should().BeTrue();

        var conditional = new HttpRequestMessage(HttpMethod.Get, url);
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag);
        (await client.SendAsync(conditional)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        head.StatusCode.Should().Be(HttpStatusCode.OK);
        head.Headers.ETag.Should().Be(response.Headers.ETag);
    }

    private async Task<JsonElement> GetJson(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<JsonElement> GetProblem(string url, HttpStatusCode status)
    {
        var response = await factory.CreateClient().GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        return JsonDocument.Parse(body).RootElement;
    }
}
