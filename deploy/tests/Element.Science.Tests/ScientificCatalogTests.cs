using System.Text.Json.Nodes;
using Element.Science.Catalog;
using Element.Science.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Tests;

public class ScientificCatalogTests
{
    private static readonly ScientificCatalog Elements = Snapshots.Elements;
    private static readonly ScientificCatalog Compounds = Snapshots.Compounds;

    private static DefaultHttpContext Context(string query = "")
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v2/elements";
        context.Request.QueryString = new QueryString(query);
        return context;
    }

    private static JsonNode Json(IActionResult result) => Snapshots.Json(result);

    [Theory]
    [InlineData("Fe")]
    [InlineData("FE")]
    [InlineData("26")]
    [InlineData("fe-26")]
    public void IdentifiersResolveToIronWithAccurateIsotopes(string identifier)
    {
        var context = Context();

        var iron = Json(Elements.Read(context.Request, identifier));

        Assert.Equal("Fe", iron["symbol"]!.GetValue<string>());
        Assert.Equal(4, iron["isotopes"]!.AsArray().Count);
        Assert.Equal(55.93493633, iron["isotopes"]![1]!["exact_mass_da"]!.GetValue<double>());
        Assert.Null(iron["isotopes"]![0]!["decay_mode"]);
    }

    [Fact]
    public void ProjectionPreservesNullAndDoesNotMutateFullRecord()
    {
        var projectedContext = Context("?fields=symbol,history.discovered_year");
        var projected = Json(Elements.Read(projectedContext.Request, "fe"));

        Assert.Equal(2, projected.AsObject().Count);
        Assert.Single(projected["history"]!.AsObject());
        Assert.Null(projected["history"]!["discovered_year"]); // iron was known in antiquity

        var fullContext = Context();
        var full = Json(Elements.Read(fullContext.Request, "fe"));
        Assert.NotNull(full["atomic_properties"]!["atomic_mass"]);
    }

    [Theory]
    [InlineData("?fields=unknown&q=no-match")]
    [InlineData("?fields=symbol,,names")]
    [InlineData("?include=isotopes.mass_number")]
    [InlineData("?pageSize=251")]
    [InlineData("?page=-1")]
    [InlineData("?view=everything")]
    public void InvalidQueriesAreRejectedEvenWhenNoResults(string query)
    {
        var context = Context(query);

        Assert.Equal(400, Assert.IsType<ObjectResult>(Elements.List(context.Request)).StatusCode);
    }

    [Fact]
    public void LargestPageHoldsAWholeCatalogue()
    {
        foreach (var catalog in new[] { Elements, Compounds })
        {
            var result = Json(catalog.List(Context("?pageSize=250&fields=id").Request));

            Assert.Equal(1, result["info"]!["pages"]!.GetValue<int>());
            Assert.Equal(catalog.Records.Count, result["results"]!.AsArray().Count);
        }
    }

    [Fact]
    public void PaginationRetainsFiltersAndProjection()
    {
        var context = Context("?category=transition&block=d&pageSize=2&fields=symbol,names");

        var result = Json(Elements.List(context.Request));
        var next = result["info"]!["next"]!.GetValue<string>();

        Assert.Contains("category=transition", next);
        Assert.Contains("block=d", next);
        Assert.Contains("fields=", next);
        Assert.Contains("page=2", next);
        Assert.Equal(2, result["results"]!.AsArray().Count);
    }

    [Fact]
    public void SummaryIsSmallerAndIncludeAddsRequestedSection()
    {
        var context = Context("?view=summary&include=isotopes");

        var result = Json(Elements.Read(context.Request, "fe"));

        Assert.NotNull(result["isotopes"]);
        Assert.Null(result["mechanical_properties"]);
        Assert.Equal("Fe", result["symbol"]!.GetValue<string>());
    }

    [Fact]
    public void EtagRevalidatesOnlySameRepresentation()
    {
        HttpResponse Read(string query, Stream body, string ifNoneMatch = "") =>
            Snapshots.Send(Elements.Read(Context(query).Request, "fe"), body, new ServiceCapacity(), ifNoneMatch);
        var tag = Read("?fields=symbol", Stream.Null).Headers.ETag.ToString();

        // Same representation + matching ETag -> 304 Not Modified without a body, still publicly cacheable.
        using var nothing = new MemoryStream();
        var revalidated = Read("?fields=symbol", nothing, tag);
        Assert.Equal(304, revalidated.StatusCode);
        Assert.Equal(0, nothing.Length);
        Assert.Equal("public, max-age=3600", revalidated.Headers.CacheControl.ToString());

        // A different projection is a different representation -> full body again.
        using var names = new MemoryStream();
        Assert.Equal(200, Read("?fields=symbol,names", names, tag).StatusCode);
        Assert.NotNull(JsonNode.Parse(names.ToArray())!["names"]);
    }

    [Fact]
    public void SearchFindsTurkishAndAsciiNames()
    {
        foreach (var query in new[] { "bakır", "bakir", "copper" })
        {
            var context = Context("?q=" + Uri.EscapeDataString(query));

            var result = Json(Elements.List(context.Request));

            Assert.Equal("Cu", result["results"]![0]!["symbol"]!.GetValue<string>());
        }
    }

    [Fact]
    public void SearchFindsNamesThatStartWithTurkishDottedI()
    {
        foreach (var query in new[] { "iyot", "İyot", "IYOT" })
        {
            var context = Context("?q=" + Uri.EscapeDataString(query));

            var result = Json(Elements.List(context.Request));

            Assert.Contains(result["results"]!.AsArray(), record => record!["symbol"]!.GetValue<string>() == "I");
        }
    }

    [Fact]
    public void SearchMatchesNameValuesButNotJsonKeysOrNulls()
    {
        var context = Context("?q=tr&fields=symbol");
        var matches = Json(Elements.List(context.Request))["results"]!.AsArray();
        Assert.Contains(matches, row => row!["symbol"]!.GetValue<string>() == "N"); // nitrogen
        Assert.DoesNotContain(matches, row => row!["symbol"]!.GetValue<string>() == "H");

        foreach (var query in new[] { "null", "\u0301" })
        {
            var empty = Context("?q=" + Uri.EscapeDataString(query));
            Assert.Empty(Json(Elements.List(empty.Request))["results"]!.AsArray());
        }
    }

    [Theory]
    [InlineData("H₂O", "h2o")]
    [InlineData("HCHO", "hcho")]
    [InlineData("XeF₂", "xef2")]
    public void SearchIncludesDisplayFormulasAndSubscripts(string query, string expectedSlug)
    {
        var context = Context("?q=" + Uri.EscapeDataString(query) + "&fields=slug");
        var rows = Json(Compounds.List(context.Request))["results"]!.AsArray();
        Assert.Contains(rows, row => row!["slug"]!.GetValue<string>() == expectedSlug);
    }

    [Theory]
    [InlineData("24547", "of2")]
    [InlineData("83674", "xef2")]
    public void FluoridesResolveToDifferentRecords(string cid, string slug)
    {
        var context = Context();
        var result = Json(Compounds.Read(context.Request, cid));
        Assert.Equal(slug, result["slug"]!.GetValue<string>());
        Assert.Equal("https://pubchem.ncbi.nlm.nih.gov/compound/" + cid, result["external_links"]!["pubchem"]!.GetValue<string>());
    }

    [Fact]
    public void SearchCombinesWithFilters()
    {
        var context = Context("?q=demir&block=d");

        var results = Json(Elements.List(context.Request))["results"]!.AsArray();

        Assert.Equal("Fe", Assert.Single(results)!["symbol"]!.GetValue<string>());
    }

    [Fact]
    public void NextLinkStaysValidWhenCallerUsedOtherPageKeyCase()
    {
        var context = Context("?Page=1&PageSize=2&block=d");
        var next = Json(Elements.List(context.Request))["info"]!["next"]!.GetValue<string>();

        // Following the link must not 400 on a duplicated "Page"/"page" key.
        var followContext = Context(next[next.IndexOf('?')..]);
        var followed = Json(Elements.List(followContext.Request));

        Assert.Equal(2, followed["info"]!["page"]!.GetValue<int>());
    }

    [Fact]
    public void AspirinHasScientificIdentityAndNoSimulatedPrices()
    {
        var context = Context();

        var aspirin = Json(Compounds.Read(context.Request, "2244"));

        Assert.Equal("aspirin", aspirin["slug"]!.GetValue<string>());
        Assert.Equal("C9H8O4", aspirin["molecular_properties"]!["molecular_formula"]!.GetValue<string>());
        Assert.Null(aspirin["priceMult"]);
        Assert.NotEmpty(aspirin["provenance"]!["sources"]!.AsArray());
    }
}
