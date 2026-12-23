using Element.Services.Compound.Infrastructure.Catalogue;
using Element.Services.Compound.Infrastructure.Entities;
using Element.Services.Compound.Infrastructure.Persistence;
using FluentAssertions;

namespace Element.Compound.Tests;

/// <summary>What makes a product valid, how one is found, and how the rows of compounds.json become products.</summary>
public class CompoundRulesTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1.5)]
    public void A_product_with_a_price_factor_that_is_not_positive_cannot_exist(double factor)
    {
        var gramsPerUnit = () => new ChemicalCompound { GramsPerUnit = (decimal)factor };
        var priceMult = () => new ChemicalCompound { PriceMult = (decimal)factor };

        gramsPerUnit.Should().Throw<ArgumentOutOfRangeException>();
        priceMult.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(" Allotrope ", "allotrope")]
    [InlineData("PREPARATION", "preparation")]
    [InlineData("compound", "compound")]
    [InlineData("alloy", "compound")]
    [InlineData(null, "compound")]
    public void An_unknown_kind_counts_as_a_compound(string? text, string kind) =>
        CompoundKinds.Parse(text).Should().Be(kind);

    [Theory]
    [InlineData("İyot")]
    [InlineData("IYOT")]
    [InlineData("ıyot")]
    [InlineData("  iyot ")]
    public void Search_does_not_depend_on_case_or_the_turkish_i(string typed) =>
        new CompoundFilter(Search: typed).Apply([Product("iyodur", nameTr: "İyot tuzu"), Product("su", nameTr: "Su")])
            .Should().ContainSingle().Which.Slug.Should().Be("iyodur");

    [Fact]
    public void A_product_is_folded_once_and_not_for_every_search()
    {
        var product = Product("agcl", nameTr: "Gümüş klorür");

        product.SearchTexts.Should().Equal("agcl", "", "", "gumus klorur", "au");
        product.SearchTexts.Should().BeSameAs(product.SearchTexts);
    }

    [Fact]
    public void A_search_does_not_run_from_one_text_into_the_next() =>
        new CompoundFilter(Search: "suau").Apply([Product("x", nameTr: "Su")]).Should().BeEmpty();

    [Fact]
    public void A_slug_is_found_in_any_case_and_only_as_a_whole()
    {
        ChemicalCompound[] products = [Product("aucl3"), Product("aucl")];

        new CompoundFilter(Slug: " AuCl ").Apply(products).Should().ContainSingle().Which.Slug.Should().Be("aucl");
        new CompoundFilter(Slug: "auc").Apply(products).Should().BeEmpty();
    }

    [Fact]
    public void Search_does_not_need_the_accents() =>
        new CompoundFilter(Search: "gumus klorur").Apply([Product("agcl", nameTr: "Gümüş klorür")]).Should().ContainSingle();

    [Theory]
    [InlineData("\uFFFE")] // not valid Unicode
    [InlineData("\u0301")] // an accent without a letter: nothing is left of it, and nothing is not "everything"
    public void Search_for_text_that_no_product_has_finds_nothing(string typed) =>
        new CompoundFilter(Search: typed).Apply([Product("su", nameTr: "Su")]).Should().BeEmpty();

    [Fact]
    public void Blank_filters_are_ignored_and_the_order_is_symbol_then_slug()
    {
        var found = new CompoundFilter(" ", "", "  ").Apply([Product("b", symbol: "Au"), Product("z", symbol: "Ag"), Product("a", symbol: "Au")]);

        found.Select(product => product.Slug).Should().Equal("z", "a", "b");
    }

    [Fact]
    public void Every_element_has_a_gram_preparation_next_to_the_rows_of_the_file()
    {
        var products = CompoundSeed.Read("""[{ "elementSymbol": " Au ", "slug": " AuCl3 ", "formula": "AuCl3", "name": "Gold(III) chloride", "nameTr": "Altın(III) klorür", "kind": "compound", "gramsPerUnit": 1, "priceMult": 1.45, "summary": "Tuz." }]""");

        products.Should().HaveCount(119);
        products[0].Should().BeEquivalentTo(
            new { Slug = "aucl3", ElementSymbol = "Au", Kind = "compound", NameTr = "Altın(III) klorür", PriceMult = 1.45m, Summary = "Tuz." });
        products.Single(product => product.Slug == "elemental-i").Should().BeEquivalentTo(
            new { ElementSymbol = "I", Kind = "preparation", NameTr = "İyot (saf gram)", GramsPerUnit = 1m, PriceMult = 1m });
    }

    [Fact]
    public void Gaps_in_the_file_are_filled_so_that_a_row_is_always_valid()
    {
        var product = CompoundSeed.Read("""[{ "elementSymbol": "Au", "slug": "x", "kind": "alloy", "gramsPerUnit": -2, "nameTr": " ", "imageHint": "gold.png" }]""")[0];

        product.Should().BeEquivalentTo(
            new { Formula = "Au", Name = "x", NameTr = "x", Kind = "compound", GramsPerUnit = 1m, PriceMult = 1m, Summary = "", ImageUrl = "gold.png" });
    }

    [Fact]
    public void The_first_row_wins_on_a_duplicate_slug_and_a_row_without_symbol_or_slug_is_skipped()
    {
        var products = CompoundSeed.Read("""
            [{ "elementSymbol": "Au", "slug": "elemental-au", "name": "From the file" },
             { "elementSymbol": "Au", "slug": "ELEMENTAL-AU", "name": "Second" },
             { "slug": "no-symbol" }, { "elementSymbol": "Au" }]
            """);

        products.Should().HaveCount(118);
        products.Single(product => product.Slug == "elemental-au").Name.Should().Be("From the file");
    }

    private static ChemicalCompound Product(string slug, string symbol = "Au", string nameTr = "") =>
        new() { Slug = slug, ElementSymbol = symbol, NameTr = nameTr };
}
