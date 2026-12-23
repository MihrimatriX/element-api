using System.Globalization;
using Element.Shared.Text;
using FluentAssertions;

namespace Element.Services.UnitTests.Shared;

/// <summary>One folding for every v1 search: what a person types finds the name, and no text at all is an error.</summary>
public class SearchTextTests
{
    [Theory]
    [InlineData("İYOT", "iyot")]
    [InlineData("IYOT", "iyot")]
    [InlineData("ıyot", "iyot")]
    [InlineData("Bakır", "bakir")]
    [InlineData("Gümüş klorür", "gumus klorur")]
    [InlineData("ÇĞÖŞÜ", "cgosu")]
    [InlineData("gu\u0308mu\u0308s\u0327", "gumus")] // the accents as characters of their own
    [InlineData("AuCl3 (79)", "aucl3 (79)")]
    [InlineData("", "")]
    public void Fold_LeavesOnlyWhatASearchCompares(string text, string folded) =>
        SearchText.Fold(text).Should().Be(folded);

    [Fact]
    public void Fold_DoesNotDependOnTheCultureOfTheServer()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            SearchText.Fold("IRIDIUM").Should().Be("iridium");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Fold_TakesTextThatIsNotValidUnicode()
    {
        // Not InlineData: an attribute cannot hold half a surrogate pair. string.Normalize throws on all three.
        foreach (var text in new[] { "\uFFFE", "gold" + (char)0xD800, (char)0xDC00 + "gold" })
        {
            SearchText.Fold(text).Should().Be(text);
        }
    }
}
