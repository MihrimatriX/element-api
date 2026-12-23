using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Element.Science.Tests;

/// <summary>
/// The v2 endpoints over HTTP, with the real snapshots: what each one answers, how it refuses bad input, and the headers around it.
/// Facts used here are ones that filling empty fields in the snapshot cannot change.
/// </summary>
public sealed class ScienceApiTests(ScienceApiTests.ApiHost host) : IClassFixture<ScienceApiTests.ApiHost>
{
    private readonly HttpClient _client = host.CreateClient();

    private async Task<JsonNode> Json(string url)
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} answered {1}", url, body);
        return JsonNode.Parse(body)!;
    }

    private static string[] Column(JsonNode list, string key) => list.AsArray().Select(row => row![key]!.ToString()).ToArray();

    private async Task<string[]> Symbols(string query) => Column((await Json("/api/v2/elements?pageSize=250&" + query))["results"]!, "symbol");

    private async Task<string[]> Slugs(string query) => Column((await Json("/api/v2/compounds?pageSize=250&" + query))["results"]!, "slug");

    [Theory]
    [InlineData("/api/v2")]
    [InlineData("/api/v2/elements")]
    [InlineData("/api/v2/elements?format=csv")]
    [InlineData("/api/v2/elements/fe")]
    [InlineData("/api/v2/elements/fe/compounds")]
    [InlineData("/api/v2/elements/fe/neighbors")]
    [InlineData("/api/v2/elements/compare?ids=fe,cu")]
    [InlineData("/api/v2/compounds")]
    [InlineData("/api/v2/compounds/h2o")]
    [InlineData("/api/v2/search?q=demir")]
    [InlineData("/api/v2/classifications")]
    [InlineData("/api/v2/properties")]
    [InlineData("/api/v2/properties/density")]
    [InlineData("/api/v2/properties/density?format=csv")]
    [InlineData("/api/v2/coverage")]
    [InlineData("/api/v2/openapi.json")]
    public async Task Every_read_answers_head_and_revalidates_by_etag(string url)
    {
        using var get = await _client.GetAsync(url);
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        get.Headers.ETag!.IsWeak.Should().BeTrue();
        get.Headers.CacheControl!.ToString().Should().Be("public, max-age=3600");

        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        head.StatusCode.Should().Be(HttpStatusCode.OK);
        head.Headers.ETag.Should().Be(get.Headers.ETag);
        // That the body itself stays away is Kestrel's work: TransportTests looks at a real socket.
        head.Content.Headers.ContentLength.Should().Be((await get.Content.ReadAsByteArrayAsync()).Length);
        head.Content.Headers.ContentType.Should().Be(get.Content.Headers.ContentType);

        var conditional = new HttpRequestMessage(HttpMethod.Get, url);
        conditional.Headers.IfNoneMatch.Add(get.Headers.ETag);
        using var unchanged = await _client.SendAsync(conditional);
        unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
        (await unchanged.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    [Theory]
    // Numbers and pages
    [InlineData("/api/v2/elements?pageSize=251", "pageSize")]
    [InlineData("/api/v2/elements?pageSize=0", "pageSize")]
    [InlineData("/api/v2/elements?page=2147483648", "page")]
    [InlineData("/api/v2/elements?page=1&page=2", "page")]
    [InlineData("/api/v2/elements?density_min=NaN", "density_min")]
    [InlineData("/api/v2/elements?density_min=Infinity", "density_min")]
    [InlineData("/api/v2/elements?density_max=1e999", "density_max")]
    [InlineData("/api/v2/elements?density_min=1,5", "density_min")]
    [InlineData("/api/v2/elements?density_min=1&density_min=2", "density_min")]
    [InlineData("/api/v2/elements?density_min=5&density_max=4", "density_max")]
    [InlineData("/api/v2/elements?weight_min=1", "melting_point")]
    [InlineData("/api/v2/elements?_max=1", "melting_point")]
    [InlineData("/api/v2/compounds?density_min=1", "molecular_weight")]
    // Lists
    [InlineData("/api/v2/elements?ids=fe,nope,zz", "nope, zz")]
    [InlineData("/api/v2/elements?ids=fe,,cu", "ids")]
    [InlineData("/api/v2/elements?ids=%20", "ids")]
    [InlineData("/api/v2/elements?sort=weight", "melting_point")]
    [InlineData("/api/v2/elements?sort=slug", "symbol")]
    [InlineData("/api/v2/elements?sort=-", "melting_point")]
    [InlineData("/api/v2/elements?sort=name,symbol&sort=density,atomic_mass", "sort")]
    [InlineData("/api/v2/compounds?sort=symbol", "slug")]
    [InlineData("/api/v2/elements?has=media.nothing", "media.nothing")]
    [InlineData("/api/v2/elements?state=plasma", "expected")]
    [InlineData("/api/v2/elements?format=xml", "csv")]
    // Filters of the other catalogue
    [InlineData("/api/v2/elements?contains=fe", "compounds only")]
    [InlineData("/api/v2/elements?made_of=fe", "compounds only")]
    [InlineData("/api/v2/elements?hazard=H301", "compounds only")]
    [InlineData("/api/v2/compounds?state=solid", "elements only")]
    [InlineData("/api/v2/compounds?category=alkali", "elements only")]
    [InlineData("/api/v2/compounds?contains=fe,xx", "xx")]
    [InlineData("/api/v2/compounds?made_of=xx", "xx")]
    // The same rules on the endpoints that reuse the list
    [InlineData("/api/v2/elements/fe/compounds?block=d", "elements only")]
    [InlineData("/api/v2/elements/random?contains=fe", "compounds only")]
    [InlineData("/api/v2/compounds/random?hazard=,", "hazard")]
    // Analysis
    [InlineData("/api/v2/elements/compare", "ids")]
    [InlineData("/api/v2/elements/compare?ids=fe", "2 to 10")]
    [InlineData("/api/v2/elements/compare?ids=fe,26,FE", "2 to 10")]
    [InlineData("/api/v2/elements/compare?ids=1,2,3,4,5,6,7,8,9,10,11", "10")]
    [InlineData("/api/v2/elements/compare?ids=fe,zz", "zz")]
    [InlineData("/api/v2/elements/compare?ids=fe,cu&properties=colour", "melting_point")]
    [InlineData("/api/v2/search", "q")]
    [InlineData("/api/v2/search?q=%20%20", "q")]
    [InlineData("/api/v2/search?q=fe&limit=51", "limit")]
    [InlineData("/api/v2/search?q=fe&limit=0", "limit")]
    [InlineData("/api/v2/properties/density?group_by=colour", "category")]
    [InlineData("/api/v2/properties/density?format=xml", "csv")]
    [InlineData("/api/v2/elements/%20", "identifier")]
    public async Task Bad_queries_are_a_400_that_names_the_problem(string url, string hint)
    {
        await ExpectProblem(url, HttpStatusCode.BadRequest, hint);
    }

    [Theory]
    [InlineData("/api/v2/elements/zz", "symbol")]
    [InlineData("/api/v2/elements/f%C4%B1%0D%0A", "symbol")]
    [InlineData("/api/v2/elements/zz/compounds", "symbol")]
    [InlineData("/api/v2/elements/zz/neighbors", "symbol")]
    [InlineData("/api/v2/compounds/zz", "PubChem CID")]
    [InlineData("/api/v2/properties/colour", "melting_point")]
    [InlineData("/api/v2/elements/random?category=halogen&block=s", "filters")]
    [InlineData("/api/v2/nothing", "/api/v2")]
    [InlineData("/api/v2/elements/fe/nothing", "/api/v2")]
    public async Task Unknown_things_are_a_404_that_says_what_to_use(string url, string hint)
    {
        await ExpectProblem(url, HttpStatusCode.NotFound, hint);
    }

    private async Task ExpectProblem(string url, HttpStatusCode status, string hint)
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.ToString().Should().Be("no-store");
        response.Headers.ETag.Should().BeNull();
        var problem = JsonNode.Parse(body)!;
        problem["status"]!.GetValue<int>().Should().Be((int)status);
        problem["title"]!.GetValue<string>().Should().NotBeEmpty();
        problem["detail"]!.GetValue<string>().Should().Contain(hint);
        Uri.UnescapeDataString(url).Should().StartWith(problem["instance"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_huge_page_number_is_an_empty_page()
    {
        var page = await Json("/api/v2/elements?page=2147483647&pageSize=250");

        page["info"]!["count"]!.GetValue<int>().Should().Be(118);
        page["results"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Comma_means_or_and_different_filters_mean_and()
    {
        (await Symbols("group=1,2&period=2,3")).Should().Equal("Li", "Be", "Na", "Mg");
        (await Symbols("category=noble,halogen&period=2")).Should().Equal("F", "Ne");
        (await Symbols("category=unheard-of")).Should().BeEmpty();
    }

    [Fact]
    public async Task Expected_states_are_not_measured_states()
    {
        var expected = await Symbols("state=expected&fields=symbol,thermodynamic_properties.standard_state");
        var solidOrGas = await Symbols("state=solid,gas");

        (await Symbols("state=liquid")).Should().BeEquivalentTo("Br", "Hg");
        expected.Should().Contain("Og");
        solidOrGas.Should().Contain(["Fe", "He"]).And.NotContain(expected);
    }

    [Fact]
    public async Task Ids_keep_the_callers_order_and_collapse_duplicates()
    {
        (await Symbols("ids=cu,Fe,29,h-1,cu-29")).Should().Equal("Cu", "Fe", "H");
        (await Symbols("ids=cu,fe,h&sort=atomic_number")).Should().Equal("H", "Fe", "Cu");
        (await Symbols("ids=cu,fe,h&block=d")).Should().Equal("Cu", "Fe");
        (await Slugs("ids=2244,h2o")).Should().Equal("aspirin", "h2o");
    }

    [Fact]
    public async Task Range_is_inclusive_and_leaves_out_missing_values()
    {
        (await Symbols("atomic_number_min=26&atomic_number_max=28")).Should().Equal("Fe", "Co", "Ni");
        (await Symbols("atomic_mass_min=55.845&atomic_mass_max=55.845")).Should().Equal("Fe");

        // Every number is above -1, so only elements without one can be missing.
        var measured = await Json("/api/v2/elements?pageSize=250&electronegativity_min=-1&fields=symbol,atomic_properties.electronegativity.pauling");
        measured["results"]!.AsArray().Should().NotBeEmpty()
            .And.OnlyContain(row => row!["atomic_properties"]!["electronegativity"]!["pauling"] != null);
    }

    [Theory]
    [InlineData("electronegativity", 1)]
    [InlineData("-electronegativity", -1)]
    public async Task Sort_puts_missing_values_last_in_both_directions(string sort, int direction)
    {
        var list = await Json($"/api/v2/elements?pageSize=250&sort={sort}&fields=atomic_number,atomic_properties.electronegativity.pauling");
        var rows = list["results"]!.AsArray()
            .Select(row => (Number: row!["atomic_number"]!.GetValue<int>(), Value: row["atomic_properties"]!["electronegativity"]!["pauling"]?.GetValue<double>()))
            .ToArray();

        rows.Should().HaveCount(118);
        var measured = rows.TakeWhile(row => row.Value != null).ToArray();
        rows.Skip(measured.Length).Should().OnlyContain(row => row.Value == null);
        // Equal values stay in table order.
        measured.Should().Equal(measured.OrderBy(row => direction * row.Value).ThenBy(row => row.Number));
    }

    [Fact]
    public async Task Sort_takes_several_keys_and_knows_the_turkish_alphabet()
    {
        (await Symbols("category=transition&sort=-melting_point")).First().Should().Be("W");
        // Fe and Al have the same covalent radius, so the second key decides between them.
        (await Symbols("ids=fe,al,cu&sort=-covalent_radius,name")).Should().Equal("Al", "Fe", "Cu");
        (await Symbols("ids=fe,al,cu&sort=-covalent_radius,-name")).Should().Equal("Fe", "Al", "Cu");

        // Cıva, Çinko, Demir ... Hidrojen, Holmiyum, İndiyum ... Osmiyum, Paladyum, not the ASCII order that puts Çinko and İndiyum last.
        (await Symbols("ids=in,hg,h,zn,cr,s,pb,fe,si,sg&sort=name")).Should()
            .Equal("Hg", "Zn", "Fe", "H", "In", "Cr", "Pb", "S", "Sg", "Si");
        (await Symbols("ids=fe,cu,au&sort=name_en")).Should().Equal("Cu", "Au", "Fe");
        (await Slugs("ids=h2o,aspirin,co2&sort=-molecular_weight")).Should().Equal("aspirin", "co2", "h2o");
    }

    [Fact]
    public async Task Has_keeps_records_that_hold_data_at_every_path()
    {
        var withPhoto = await Json("/api/v2/elements?pageSize=250&has=media.photo,isotopes&fields=symbol,media.photo,isotopes");
        withPhoto["results"]!.AsArray().Should().NotBeEmpty()
            .And.OnlyContain(row => row!["media"]!["photo"] != null && row["isotopes"]!.AsArray().Count > 0);

        // media.structure is in every element record and always null; the photo's url exists only where there is a photo.
        (await Symbols("has=media.photo.url")).Should().Equal(Column(withPhoto["results"]!, "symbol").Union(await Symbols("has=media.photo")));
        (await Slugs("has=media.structure&ids=h2o")).Should().Equal("h2o");
        // An object whose values are all null, as nfpa_704 of water, is no data, and neither is a field no record fills.
        (await Slugs("has=safety.nfpa_704&ids=h2o,nh3")).Should().Equal("nh3");
        (await Slugs("has=bioactivity_and_pharmacology.elimination_half_life_hours")).Should().BeEmpty();
    }

    [Fact]
    public async Task Compounds_filter_by_their_elements_and_hazard_codes()
    {
        (await Slugs("contains=fe,o")).Should().Contain(["fe2o3", "fe3o4", "feso4"]).And.NotContain(["fecl2", "h2o"]);
        (await Slugs("made_of=h,8")).Should().BeEquivalentTo("h2o", "h2o2");
        (await Slugs("contains=c&made_of=c,o")).Should().BeEquivalentTo("co", "co2");

        var hazardous = await Json("/api/v2/compounds?pageSize=250&hazard=h300,H330&fields=slug,safety.ghs.hazard_codes");
        hazardous["results"]!.AsArray().Should().NotBeEmpty()
            .And.OnlyContain(row => row!["safety"]!["ghs"]!["hazard_codes"]!.AsArray().Any(code => code!.ToString() == "H300" || code.ToString() == "H330"));
        (await Slugs("hazard=h300")).Should().NotBeEmpty().And.Equal(await Slugs("hazard=H300"));
    }

    [Fact]
    public async Task Compounds_of_an_element_are_the_compound_list_with_contains()
    {
        (await Json("/api/v2/elements/26/compounds?pageSize=250&fields=slug"))["results"]!.ToJsonString()
            .Should().Be((await Json("/api/v2/compounds?contains=fe&pageSize=250&fields=slug"))["results"]!.ToJsonString());

        var narrowed = await Json("/api/v2/elements/fe/compounds?contains=o&fields=slug&pageSize=1");
        narrowed["info"]!["next"]!.GetValue<string>().Should().StartWith("/api/v2/elements/fe/compounds?contains=o&");
        narrowed["info"]!["count"]!.GetValue<int>().Should().Be((await Slugs("contains=fe,o")).Length);
    }

    [Theory]
    [InlineData("/api/v2/elements?category=transition&sort=-density&density_min=1&fields=symbol,names.tr&has=isotopes&pageSize=7&q=a")]
    [InlineData("/api/v2/compounds?contains=o&sort=name&pageSize=40&view=summary&include=safety.ghs")]
    [InlineData("/api/v2/elements/o/compounds?pageSize=50&fields=slug")]
    public async Task Following_next_visits_every_match_once_and_the_headers_say_the_same(string url)
    {
        var seen = new List<string>();
        string? previous = null;
        for (var next = url; next != null;)
        {
            using var response = await _client.GetAsync(next);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var list = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var info = list["info"]!;
            seen.AddRange(list["results"]!.AsArray().Select(row => (row!["symbol"] ?? row["slug"])!.ToString()));

            response.Headers.GetValues("X-Total-Count").Should().Equal(info["count"]!.ToString());
            var links = response.Headers.TryGetValues("Link", out var values) ? string.Join(", ", values) : "";
            links.Contains("rel=\"next\"").Should().Be(info["next"] != null);
            links.Contains("rel=\"prev\"").Should().Be(previous != null);
            if (info["next"] != null)
                links.Should().Contain($"<{info["next"]}>; rel=\"next\"");

            previous = next;
            next = info["next"]?.GetValue<string>();
            if (next == null)
                seen.Should().HaveCount(info["count"]!.GetValue<int>()).And.OnlyHaveUniqueItems();
        }

        previous.Should().NotBe(url, "the test needs more than one page");
    }

    [Fact]
    public async Task A_single_page_has_no_link_header()
    {
        using var response = await _client.GetAsync("/api/v2/elements?pageSize=250");

        response.Headers.Contains("Link").Should().BeFalse();
        response.Headers.GetValues("X-Total-Count").Should().Equal("118");
    }

    [Fact]
    public async Task Csv_has_the_same_rows_as_json_and_columns_that_do_not_depend_on_the_page()
    {
        const string query = "fields=symbol,names,isotopes,media,editorial.uses&pageSize=1";
        using var hydrogen = await _client.GetAsync($"/api/v2/elements?{query}&ids=h&format=csv");
        using var iron = await _client.GetAsync($"/api/v2/elements?{query}&ids=fe&format=csv");

        iron.Content.Headers.ContentType!.ToString().Should().Be("text/csv; charset=utf-8");
        iron.Content.Headers.ContentDisposition!.ToString().Should().Be("inline; filename=\"elements.csv\"");
        iron.Headers.GetValues("X-Total-Count").Should().Equal("1");

        var ironLines = (await iron.Content.ReadAsStringAsync()).Split("\r\n");
        ironLines.Should().HaveCount(3, "a header, one row and the end of the last line").And.HaveElementAt(2, "");
        ironLines[0].Should().StartWith("symbol,names.tr,names.en,names.la,names.de,isotopes,media.photo.url,").And.EndWith(",media.structure,editorial.uses");
        // A list of objects is quoted JSON, a list of strings is joined.
        ironLines[1].Should().StartWith("Fe,Demir,Iron,Ferrum,Eisen,\"[{\"\"mass_number\"\":54,").And.EndWith(";Elektrik motorları");
        // Hydrogen has no photo and still has the photo columns.
        (await hydrogen.Content.ReadAsStringAsync()).Split("\r\n")[0].Should().Be(ironLines[0]);
    }

    [Fact]
    public async Task Csv_pages_link_to_csv_pages()
    {
        using var first = await _client.GetAsync("/api/v2/compounds?format=csv&fields=slug&pageSize=2");
        var link = first.Headers.GetValues("Link").Single();
        using var second = await _client.GetAsync(link[1..link.IndexOf('>')]);

        (await first.Content.ReadAsStringAsync()).Should().Be("slug\r\nh2o\r\nlicl\r\n");
        second.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        (await second.Content.ReadAsStringAsync()).Should().StartWith("slug\r\n").And.NotContain("h2o");
    }

    [Fact]
    public async Task Random_respects_filters_and_projection_and_is_never_cached()
    {
        using var response = await _client.GetAsync("/api/v2/elements/random?category=noble&period=2,3");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().BeNull();
        response.Headers.CacheControl!.ToString().Should().Be("no-store");
        var element = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        element["symbol"]!.GetValue<string>().Should().BeOneOf("Ne", "Ar");
        element["isotopes"].Should().NotBeNull("the default view is full");

        (await Json("/api/v2/compounds/random?ids=h2o&fields=slug")).ToJsonString().Should().Be("{\"slug\":\"h2o\"}");
        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/v2/compounds/random"));
        head.StatusCode.Should().Be(HttpStatusCode.OK);
        head.Headers.ETag.Should().BeNull();
    }

    [Theory]
    [InlineData("fe", "Mn", "Co", null, "Ru")]
    [InlineData("na", "Ne", "Mg", "Li", "K")]
    [InlineData("h", null, "He", null, "Li")]
    [InlineData("og", "Ts", null, "Rn", null)]
    [InlineData("la", "Ba", "Ce", null, null)] // f-block elements have no group
    public async Task Neighbors_follow_the_table(string identifier, string? previous, string? next, string? above, string? below)
    {
        var neighbors = await Json($"/api/v2/elements/{identifier}/neighbors");

        neighbors["previous"]?["symbol"]?.ToString().Should().Be(previous);
        neighbors["next"]?["symbol"]?.ToString().Should().Be(next);
        neighbors["above"]?["symbol"]?.ToString().Should().Be(above);
        neighbors["below"]?["symbol"]?.ToString().Should().Be(below);
    }

    [Fact]
    public async Task Neighbors_list_the_rest_of_the_group_and_period()
    {
        var neon = await Json("/api/v2/elements/ne/neighbors");
        neon["element"]!.ToJsonString().Should().Be("{\"atomic_number\":10,\"symbol\":\"Ne\",\"names\":{\"tr\":\"Neon\",\"en\":\"Neon\"}}");
        Column(neon["same_group"]!, "symbol").Should().Equal("He", "Ar", "Kr", "Xe", "Rn", "Og");
        Column(neon["same_period"]!, "symbol").Should().Equal("Li", "Be", "B", "C", "N", "O", "F");

        (await Json("/api/v2/elements/la/neighbors"))["same_group"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Compare_names_the_highest_and_lowest_but_not_on_a_tie()
    {
        var comparison = await Json("/api/v2/elements/compare?ids=cu,fe,al&properties=melting_point,covalent_radius");
        Column(comparison["elements"]!, "symbol").Should().Equal("Cu", "Fe", "Al");
        Column(comparison["properties"]!, "key").Should().Equal("melting_point", "covalent_radius");

        var melting = comparison["properties"]![0]!;
        melting["unit"]!.GetValue<string>().Should().Be("K");
        melting["values"]![1]!.ToJsonString().Should().Be("{\"symbol\":\"Fe\",\"value\":1811}");
        melting["highest"]!.GetValue<string>().Should().Be("Fe");
        melting["lowest"]!.GetValue<string>().Should().Be("Al");

        // Fe and Al share the largest covalent radius in this set.
        comparison["properties"]![1]!["highest"].Should().BeNull();
        comparison["properties"]![1]!["lowest"]!.GetValue<string>().Should().Be("Cu");

        var everything = await Json("/api/v2/elements/compare?ids=fe,cu");
        Column(everything["properties"]!, "key").Should().Equal(Column((await Json("/api/v2/properties"))["results"]!, "key"));
    }

    [Fact]
    public async Task Index_names_documents_and_endpoints_that_exist()
    {
        var index = await Json("/api/v2");
        index["data"]!["elements"]!.GetValue<int>().Should().Be(118);
        index["data"]!["retrieved_at"]!.GetValue<string>().Should().NotBeEmpty();
        (await Json(index["openapi"]!.GetValue<string>()))["openapi"].Should().NotBeNull();

        foreach (var path in Column(index["endpoints"]!, "path"))
        {
            var url = path.Replace("{key}", "density").Replace("{identifier}", path.Contains("compounds/{") ? "h2o" : "fe");
            using var response = await _client.GetAsync(url);
            // An endpoint that needs parameters says so; a path that does not exist would be a 404.
            response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.BadRequest], url);
        }
    }

    [Fact]
    public async Task Search_ranks_whole_matches_before_beginnings_before_the_rest()
    {
        var iron = await Json("/api/v2/search?q=DEMİR&limit=50");
        iron["results"]![0]!.ToJsonString().Should().Be(
            "{\"type\":\"element\",\"id\":\"fe-26\",\"symbol\":\"Fe\",\"names\":{\"tr\":\"Demir\",\"en\":\"Iron\"},\"match\":\"exact\",\"href\":\"/api/v2/elements/fe\"}");
        iron["results"]!.AsArray().Skip(1).Should().OnlyContain(hit => hit!["match"]!.ToString() == "prefix" && hit["type"]!.ToString() == "compound");

        // "asit" starts the second word of an acid's name; "ksit" is only inside "oksit".
        Column((await Json("/api/v2/search?q=asit&limit=50"))["results"]!, "match").Should().NotBeEmpty().And.OnlyContain(match => match == "prefix");
        Column((await Json("/api/v2/search?q=ksit"))["results"]!, "match").Should().NotBeEmpty().And.OnlyContain(match => match == "contains");

        // Co is cobalt and carbon monoxide: both whole matches, the element first.
        var co = (await Json("/api/v2/search?q=co"))["results"]!;
        co[0]!["symbol"]!.ToString().Should().Be("Co");
        co[1]!["slug"]!.ToString().Should().Be("co");
        co[1]!["match"]!.ToString().Should().Be("exact");
    }

    [Theory]
    [InlineData("26", "/api/v2/elements/fe")]
    [InlineData("2244", "/api/v2/compounds/aspirin")]
    [InlineData("h₂so₄", "/api/v2/compounds/h2so4")]
    [InlineData("bakir", "/api/v2/elements/cu")]
    public async Task Search_finds_numbers_formulas_and_folded_names_first(string query, string href)
    {
        var first = (await Json("/api/v2/search?q=" + Uri.EscapeDataString(query)))["results"]![0]!;

        first["match"]!.GetValue<string>().Should().Be("exact");
        first["href"]!.GetValue<string>().Should().Be(href);
        await Json(href);
    }

    [Fact]
    public async Task Search_counts_every_match_and_returns_up_to_the_limit()
    {
        var page = await Json("/api/v2/search?q=oksit&limit=3");

        page["results"]!.AsArray().Should().HaveCount(3);
        page["count"]!.GetValue<int>().Should().Be((await Symbols("q=oksit")).Length + (await Slugs("q=oksit")).Length);
        (await Json("/api/v2/search?q=qqqq"))["count"]!.GetValue<int>().Should().Be(0);
    }

    [Fact]
    public async Task Classifications_link_to_lists_of_exactly_their_elements()
    {
        var classifications = await Json("/api/v2/classifications");

        foreach (var (_, entries) in classifications.AsObject())
        {
            foreach (var entry in entries!.AsArray())
            {
                var symbols = entry!["symbols"]!.AsArray().Select(symbol => symbol!.ToString()).ToArray();
                entry["count"]!.GetValue<int>().Should().Be(symbols.Length);
                Column((await Json(entry["href"] + "&pageSize=250"))["results"]!, "symbol").Should().Equal(symbols);
            }
        }

        // Nothing falls between the labels: every element has a category, a block, a period and a state.
        foreach (var dimension in new[] { "categories", "blocks", "periods", "states" })
            classifications[dimension]!.AsArray().Sum(entry => entry!["count"]!.GetValue<int>()).Should().Be(118, dimension);
        classifications["groups"]!.AsArray().Select(entry => entry!["value"]!.GetValue<int>()).Should().Equal(Enumerable.Range(1, 18));
        classifications["categories"]![0]!["name"]!["tr"]!.GetValue<string>().Should().Be("Alkali metal");
        classifications["groups"]![0]!.AsObject().ContainsKey("name").Should().BeFalse();
    }

    [Fact]
    public async Task Properties_describe_what_the_snapshot_holds()
    {
        var properties = await Json("/api/v2/properties");
        var results = properties["results"]!.AsArray();

        properties["info"]!["count"]!.GetValue<int>().Should().Be(results.Count);
        results.Should().OnlyContain(row => row!["available"]!.GetValue<int>() > 0
            && row["available"]!.GetValue<int>() + row["missing"]!.GetValue<int>() == 118);

        var electronegativity = results.Single(row => row!["key"]!.ToString() == "electronegativity")!;
        electronegativity["max"]!["symbol"]!.GetValue<string>().Should().Be("F");
        electronegativity["max"]!["value"]!.GetValue<double>().Should().Be(3.98);
        electronegativity["unit"].Should().BeNull();

        foreach (var row in results)
        {
            var detail = await Json(row!["href"]!.GetValue<string>());
            detail["statistics"]!["count"]!.GetValue<int>().Should().Be(row["available"]!.GetValue<int>());
            // The path is a real field that list and record requests can select.
            await Json("/api/v2/elements/fe?fields=" + row["path"]);
        }
    }

    [Fact]
    public async Task Property_detail_ranks_every_element_and_groups_on_request()
    {
        var numbers = await Json("/api/v2/properties/atomic_number?group_by=period");

        // 1..118: mean and median 59.5, population variance (n² - 1) / 12.
        var statistics = numbers["statistics"]!;
        statistics["count"]!.GetValue<int>().Should().Be(118);
        statistics["mean"]!.GetValue<double>().Should().Be(59.5);
        statistics["median"]!.GetValue<double>().Should().Be(59.5);
        statistics["standard_deviation"]!.GetValue<double>().Should().BeApproximately(Math.Sqrt((118 * 118 - 1) / 12.0), 1e-6);
        numbers["values"]![0]!.ToJsonString().Should().Be("{\"atomic_number\":1,\"symbol\":\"H\",\"value\":1,\"rank\":118}");
        numbers["groups"]![0]!.ToJsonString().Should().Be("{\"value\":1,\"count\":2,\"mean\":1.5,\"median\":1.5,\"min\":1,\"max\":2}");
        numbers["groups"]!.AsArray().Should().HaveCount(7);

        var electronegativity = await Json("/api/v2/properties/electronegativity");
        var values = electronegativity["values"]!.AsArray();
        values.Should().HaveCount(118);
        values.Single(row => row!["symbol"]!.ToString() == "F")!["rank"]!.GetValue<int>().Should().Be(1);
        values.Where(row => row!["value"] == null).Should().OnlyContain(row => row!["rank"] == null);
        electronegativity.AsObject().ContainsKey("groups").Should().BeFalse();
    }

    [Fact]
    public async Task Property_csv_is_one_row_per_element()
    {
        using var response = await _client.GetAsync("/api/v2/properties/atomic_number?format=csv");
        response.Content.Headers.ContentDisposition!.FileName.Should().Be("atomic_number.csv");
        var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n");
        lines.Should().HaveCount(120).And.StartWith(["atomic_number,symbol,value,rank", "1,H,1,118"]);

        // La has no group: the cell is empty, not a guess.
        (await _client.GetStringAsync("/api/v2/properties/atomic_number?format=csv&group_by=group")).Split("\r\n")
            .Should().StartWith(["atomic_number,symbol,value,rank,group", "1,H,1,118,1"]).And.Contain("57,La,57,62,");
    }

    [Theory]
    [InlineData("/api/v2/elements/zz", "/api/v2/search?q=zz")]
    [InlineData("/api/v2/elements/bak%C4%B1r%20tel%26/compounds", "/api/v2/search?q=bak%C4%B1r%20tel%26")]
    [InlineData("/api/v2/elements/zz/neighbors", "/api/v2/search?q=zz")]
    [InlineData("/api/v2/compounds/zz", "/api/v2/search?q=zz")]
    public async Task An_unknown_record_points_to_the_search_for_it(string url, string search)
    {
        await ExpectProblem(url, HttpStatusCode.NotFound, search);
        (await _client.GetAsync(search)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unknown_record_with_a_very_long_name_points_to_the_search_without_repeating_it()
    {
        var problem = await _client.GetAsync("/api/v2/elements/" + new string('z', 121));

        problem.StatusCode.Should().Be(HttpStatusCode.NotFound);
        // 121 characters are more than q takes, so the link would be a 400.
        (await problem.Content.ReadAsStringAsync()).Should().Contain("/api/v2/search?q=").And.NotContain("search?q=z");
    }

    [Theory]
    [InlineData("/api/v2/elements?view=FULL&pageSize=2", "/api/v2/elements?view=full&pageSize=2")]
    [InlineData("/api/v2/elements/fe?view=Summary", "/api/v2/elements/fe?view=summary")]
    [InlineData("/api/v2/elements?format=CSV&fields=symbol", "/api/v2/elements?format=csv&fields=symbol")]
    [InlineData("/api/v2/properties/density?group_by=Category", "/api/v2/properties/density?group_by=category")]
    [InlineData("/api/v2/properties/density?group_by=STATE&format=Csv", "/api/v2/properties/density?group_by=state&format=csv")]
    [InlineData("/api/v2/properties/Density", "/api/v2/properties/density")]
    [InlineData("/api/v2/search?q=demir&format=JSON", "/api/v2/search?q=demir&format=json")]
    // A trailing comma, as a program writes it that adds one after every value
    [InlineData("/api/v2/elements?ids=cu,fe,&fields=symbol", "/api/v2/elements?ids=cu,fe&fields=symbol")]
    [InlineData("/api/v2/elements?sort=-density,&fields=symbol", "/api/v2/elements?sort=-density&fields=symbol")]
    [InlineData("/api/v2/elements?fields=symbol,names.tr,", "/api/v2/elements?fields=symbol,names.tr")]
    [InlineData("/api/v2/elements/fe?view=summary&include=isotopes,%20", "/api/v2/elements/fe?view=summary&include=isotopes")]
    [InlineData("/api/v2/elements?has=media.photo,&fields=symbol", "/api/v2/elements?has=media.photo&fields=symbol")]
    [InlineData("/api/v2/elements?category=noble,&fields=symbol", "/api/v2/elements?category=noble&fields=symbol")]
    [InlineData("/api/v2/elements?state=liquid,&fields=symbol", "/api/v2/elements?state=liquid&fields=symbol")]
    [InlineData("/api/v2/compounds?contains=fe,o,&fields=slug", "/api/v2/compounds?contains=fe,o&fields=slug")]
    [InlineData("/api/v2/compounds?made_of=h,o,&fields=slug", "/api/v2/compounds?made_of=h,o&fields=slug")]
    [InlineData("/api/v2/compounds?hazard=H300,&fields=slug", "/api/v2/compounds?hazard=H300&fields=slug")]
    [InlineData("/api/v2/elements/compare?ids=fe,cu,&properties=density,", "/api/v2/elements/compare?ids=fe,cu&properties=density")]
    public async Task Spelling_that_can_mean_only_one_thing_is_accepted(string url, string canonical)
    {
        async Task<string> Rows(string address)
        {
            var body = await _client.GetStringAsync(address);
            // The page links repeat what the caller wrote.
            return body.StartsWith('{') && JsonNode.Parse(body)!["results"] is { } results ? results.ToJsonString() : body;
        }

        (await Rows(url)).Should().Be(await Rows(canonical));
    }

    [Theory]
    [InlineData("/api/v2/elements?ids=fe,,", "ids")]
    [InlineData("/api/v2/elements?ids=,fe", "ids")]
    [InlineData("/api/v2/elements?ids=,", "ids")]
    [InlineData("/api/v2/elements?fields=,", "fields")]
    [InlineData("/api/v2/elements?fields=symbol,,", "fields")]
    [InlineData("/api/v2/elements?sort=,", "sort")]
    public async Task Only_one_trailing_comma_is_forgiven(string url, string hint) =>
        await ExpectProblem(url, HttpStatusCode.BadRequest, hint);

    [Theory]
    [InlineData("/api/v2?format=csv")]
    [InlineData("/api/v2/elements/fe?format=csv")]
    [InlineData("/api/v2/elements/fe/neighbors?format=csv")]
    [InlineData("/api/v2/elements/compare?ids=fe,cu&format=CSV")]
    [InlineData("/api/v2/elements/random?format=csv")]
    [InlineData("/api/v2/compounds/random?format=csv")]
    [InlineData("/api/v2/compounds/h2o?format=csv")]
    [InlineData("/api/v2/search?q=fe&format=csv")]
    [InlineData("/api/v2/classifications?format=csv")]
    [InlineData("/api/v2/properties?format=csv")]
    [InlineData("/api/v2/coverage?format=csv")]
    [InlineData("/api/v2/openapi.json?format=csv")]
    [InlineData("/api/v2/tools/molar-mass?formula=H2O&format=csv")]
    [InlineData("/api/v2/tools/balance?equation=H2%2BO2-%3EH2O&format=csv")]
    public async Task Csv_where_there_is_none_is_a_400_that_says_where_it_is(string url)
    {
        // Each address once, although GET and HEAD can be two endpoints.
        await ExpectProblem(url, HttpStatusCode.BadRequest, "This address answers JSON only. format=csv works on "
            + "/api/v2/compounds, /api/v2/elements, /api/v2/elements/{identifier}/compounds, /api/v2/properties/{key}.");
        (await _client.GetAsync(url.Replace("csv", "json", StringComparison.OrdinalIgnoreCase))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_link_header_that_would_be_too_long_for_a_proxy_is_left_out()
    {
        async Task<(string? Link, JsonNode Info)> Page(int length)
        {
            using var response = await _client.GetAsync("/api/v2/elements?page=2&pageSize=2&fields=symbol&note=" + new string('x', length));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var link = response.Headers.TryGetValues("Link", out var values) ? string.Join(", ", values) : null;
            return (link, JsonNode.Parse(await response.Content.ReadAsStringAsync())!["info"]!);
        }

        // Next and previous repeat the query, so 1900 characters are a header just under 4 KB.
        (await Page(1900)).Link.Should().Contain("rel=\"next\"").And.Contain("rel=\"prev\"");
        var (link, info) = await Page(2100);
        link.Should().BeNull();
        info["next"]!.GetValue<string>().Should().EndWith("page=3&pageSize=2", "the body still has the links");
    }

    [Theory]
    [InlineData("{0}", true)]
    [InlineData("\"other\", {0}", true)]
    [InlineData("\"other\",{0},\"third\"", true)]
    [InlineData("{1}", true)] // the same tag without W/: If-None-Match compares weakly
    [InlineData("*", true)]
    [InlineData("\"other\", W/\"third\"", false)]
    public async Task If_none_match_takes_a_list_of_tags_or_a_star(string header, bool isUnchanged)
    {
        using var first = await _client.GetAsync("/api/v2/elements/fe");
        var tag = first.Headers.ETag!;
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/elements/fe");
        request.Headers.TryAddWithoutValidation("If-None-Match", string.Format(header, tag, tag.Tag));

        using var second = await _client.SendAsync(request);

        second.StatusCode.Should().Be(isUnchanged ? HttpStatusCode.NotModified : HttpStatusCode.OK);
        second.Headers.ETag.Should().Be(tag);
        second.Headers.CacheControl!.ToString().Should().Be("public, max-age=3600");
    }

    [Fact]
    public async Task Projection_paths_have_limits()
    {
        const string deepest = "atomic_properties.radii_pm.a.b.c.d"; // six levels: allowed, but not a field
        await ExpectProblem("/api/v2/elements?fields=" + deepest, HttpStatusCode.BadRequest, "Unknown field");
        await ExpectProblem("/api/v2/elements?fields=" + deepest + ".e", HttpStatusCode.BadRequest, "at most 6 levels deep");

        var thirtyTwo = string.Join(',', Enumerable.Repeat("symbol", 32));
        (await _client.GetAsync("/api/v2/elements?fields=" + thirtyTwo)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ExpectProblem("/api/v2/elements?fields=" + thirtyTwo + ",symbol", HttpStatusCode.BadRequest, "1 to 32");
        await ExpectProblem("/api/v2/elements?has=" + thirtyTwo + ",symbol", HttpStatusCode.BadRequest, "1 to 32");

        await ExpectProblem("/api/v2/elements?include=" + new string('x', 2048), HttpStatusCode.BadRequest, "Unknown field");
        await ExpectProblem("/api/v2/elements?include=" + new string('x', 2049), HttpStatusCode.BadRequest, "at most 2048 characters");
    }

    [Fact]
    public async Task Filter_lists_have_limits()
    {
        string Repeat(string value, int count) => string.Join(',', Enumerable.Repeat(value, count));

        foreach (var (name, value) in new[] { ("contains", "o"), ("made_of", "o"), ("hazard", "H301") })
        {
            (await _client.GetAsync($"/api/v2/compounds?{name}={Repeat(value, 118)}")).StatusCode.Should().Be(HttpStatusCode.OK);
            await ExpectProblem($"/api/v2/compounds?{name}={Repeat(value, 119)}", HttpStatusCode.BadRequest, "1 to 118");
        }

        (await _client.GetAsync("/api/v2/elements?ids=" + Repeat("fe", 250))).StatusCode.Should().Be(HttpStatusCode.OK);
        await ExpectProblem("/api/v2/elements?ids=" + Repeat("fe", 251), HttpStatusCode.BadRequest, "1 to 250");
    }

    [Fact]
    public async Task A_message_names_ten_unknown_values_and_no_more()
    {
        var ids = Enumerable.Range(1, 12).Select(number => "unknown" + number);

        await ExpectProblem("/api/v2/elements?ids=" + string.Join(',', ids), HttpStatusCode.BadRequest, "unknown9, unknown10. Use");
    }

    [Fact]
    public async Task An_empty_range_is_no_condition()
    {
        // A form sends its empty fields too. Elements without a density must stay in the list.
        (await Symbols("density_min=&density_max=")).Should().HaveCount(118);
        (await Symbols("density_min=0&density_max=")).Should().HaveCountLessThan(118);
    }

    [Fact]
    public async Task Compare_names_no_winner_when_only_one_element_has_a_value()
    {
        // Pauling's scale needs bond energies, and nobody has measured one for oganesson.
        var comparison = (await Json("/api/v2/elements/compare?ids=fe,og&properties=electronegativity"))["properties"]![0]!;

        comparison["values"]![0]!["value"].Should().NotBeNull();
        comparison["values"]![1]!["value"].Should().BeNull();
        comparison["highest"].Should().BeNull();
        comparison["lowest"].Should().BeNull();
    }

    /// <summary>The host with real data and without the per-IP limit, which has its own tests in ScienceHostTests.</summary>
    public sealed class ApiHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("Api:RequestsPerMinute", "0");
    }
}
