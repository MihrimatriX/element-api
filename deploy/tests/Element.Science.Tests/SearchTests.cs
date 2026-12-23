using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace Element.Science.Tests;

/// <summary>What q and /search find: every word of the phrase, each inside one field, the whole phrase first.</summary>
public sealed class SearchTests(ScienceApiTests.ApiHost host) : IClassFixture<ScienceApiTests.ApiHost>
{
    private readonly HttpClient _client = host.CreateClient();

    private async Task<string[]> Column(string url, string key)
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!["results"]!.AsArray().Select(row => row![key]!.ToString()).ToArray();
    }

    private Task<string[]> Slugs(string q) => Column("/api/v2/compounds?pageSize=250&fields=slug&q=" + Uri.EscapeDataString(q), "slug");

    private Task<string[]> Symbols(string q) => Column("/api/v2/elements?pageSize=250&fields=symbol&q=" + Uri.EscapeDataString(q), "symbol");

    [Theory]
    [InlineData("demir oksit", "fe2o3")] // "Demir(III) oksit": the words are not next to each other
    [InlineData("oksit demir", "fe2o3")]
    [InlineData("iron oxide", "fe2o3")]
    [InlineData("manyetit iron", "fe3o4")] // Turkish common name, English word of the IUPAC name
    [InlineData("  DEMİR \t oksit ", "fe2o3")]
    [InlineData("fe2o3 demir oxide", "fe2o3")] // slug, Turkish name, English name
    public async Task Every_word_may_match_in_its_own_field(string q, params string[] expected)
    {
        (await Slugs(q)).Should().Contain(expected);
        (await Column("/api/v2/search?limit=50&q=" + Uri.EscapeDataString(q), "id")).Should().Contain(expected);
    }

    [Fact]
    public async Task Every_word_must_match()
    {
        (await Slugs("demir qqqq")).Should().BeEmpty();
        (await Symbols("26 fe")).Should().Equal("Fe");
        (await Symbols("26 cu")).Should().BeEmpty();
        // A second word can only narrow the first.
        (await Slugs("demir")).Should().Contain(await Slugs("demir oksit"));
    }

    [Theory]
    [InlineData("demir iron")] // one name ends where the next begins
    [InlineData("fe 26")]
    public async Task Neighbouring_fields_do_not_form_a_phrase(string q)
    {
        // Both words are there, each in its own field, so the record matches, but not as the whole phrase.
        var hits = JsonNode.Parse(await _client.GetStringAsync("/api/v2/search?q=" + Uri.EscapeDataString(q)))!["results"]!.AsArray();

        hits.Single(hit => hit!["symbol"]?.ToString() == "Fe")!["match"]!.GetValue<string>().Should().Be("contains");
    }

    [Fact]
    public async Task The_whole_phrase_ranks_before_its_scattered_words()
    {
        // Neither begins a word, so both are "contains"; sodium hydroxide comes first in the snapshot.
        (await Slugs("odium oxide")).Should().Equal("naoh", "na2o");
        (await Column("/api/v2/search?q=odium%20oxide", "id")).Should().Equal("na2o", "naoh");
        (await Column("/api/v2/search?q=odium%20oxide", "match")).Should().Equal("contains", "contains");
        (await Column("/api/v2/search?q=demir%28iii%29%20oksit", "id"))[0].Should().Be("fe2o3");
    }

    [Theory]
    [InlineData("/api/v2/elements?q=")]
    [InlineData("/api/v2/compounds?q=")]
    [InlineData("/api/v2/elements/fe/compounds?q=")]
    [InlineData("/api/v2/elements/random?q=")]
    [InlineData("/api/v2/compounds/random?q=")]
    [InlineData("/api/v2/search?q=")]
    public async Task Text_that_is_not_unicode_is_a_400(string url)
    {
        foreach (var text in new[] { "%EF%BF%BE", "demir%EF%BF%BE", "%EF%BF%BE%20fe" })
        {
            using var response = await _client.GetAsync(url + text);

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, url + text);
            JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.ToString().Should().Contain("q ");
        }
    }

    [Theory]
    [InlineData("%CC%81")] // accents and nothing else
    [InlineData("%CC%81%20%CC%88")]
    [InlineData("%EF%BF%BF")] // a noncharacter that can be normalised is only text nobody has
    [InlineData("%ED%A0%80")] // half a surrogate pair arrives as U+FFFD
    public async Task Text_without_a_word_in_it_finds_nothing(string encoded)
    {
        (await Column("/api/v2/search?q=" + encoded, "id")).Should().BeEmpty();
        (await Column("/api/v2/elements?q=" + encoded, "symbol")).Should().BeEmpty();
    }
}
