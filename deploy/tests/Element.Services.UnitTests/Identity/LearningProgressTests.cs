using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>Learning progress only grows, only names what exists, and counts a lesson once its discoveries are there.</summary>
public class LearningProgressTests
{
    internal static readonly LearningCatalogue Catalogue = new(
        new HashSet<string> { "h2o", "co2", "nacl" },
        new Dictionary<string, IReadOnlyList<string>> { ["water"] = ["h2o"], ["air"] = ["co2", "h2o"] });

    [Fact]
    public void Merge_adds_what_is_new_and_keeps_what_was_there()
    {
        var progress = LearningProgress.FromAchievements(["discovery:h2o", "lesson:water"]);

        var earned = progress.Merge(["nacl", "h2o"], [], Catalogue);

        earned.Should().Equal("discovery:nacl");
        progress.Discoveries.Should().Equal("h2o", "nacl");
        progress.Lessons.Should().Equal("water");
    }

    [Fact]
    public void A_lesson_counts_together_with_the_discovery_that_completes_it_but_not_before()
    {
        var progress = LearningProgress.FromAchievements(["discovery:h2o"]);

        progress.Merge([], ["air"], Catalogue).Should().BeEmpty();
        progress.Lessons.Should().BeEmpty();

        progress.Merge(["co2"], ["air"], Catalogue).Should().Equal("discovery:co2", "lesson:air");
        progress.Lessons.Should().Equal("air");
    }

    [Fact]
    public void Sending_the_same_progress_again_earns_nothing()
    {
        var progress = LearningProgress.FromAchievements([]);
        progress.Merge(["h2o", "h2o"], ["water", "water"], Catalogue).Should().Equal("discovery:h2o", "lesson:water");

        progress.Merge(["h2o"], ["water"], Catalogue).Should().BeEmpty();
    }

    [Theory]
    [InlineData(new[] { "h2o" }, new[] { "air" }, true)]
    [InlineData(new string[0], new string[0], true)]
    [InlineData(new[] { "unobtainium" }, new string[0], false)]
    [InlineData(new[] { "H2O" }, new string[0], false)]
    [InlineData(new string[0], new[] { "alchemy" }, false)]
    [InlineData(new string?[] { null }, new string[0], false)]
    [InlineData(new string[0], new string?[] { null }, false)]
    [InlineData(new[] { "h2o", "h2o", "h2o", "h2o" }, new string[0], false)]
    [InlineData(new string[0], new[] { "air", "air", "air" }, false)]
    public void The_catalogue_knows_only_its_own_entries_and_no_list_longer_than_itself(string?[] discoveries, string?[] lessons, bool known) =>
        Catalogue.Knows(discoveries, lessons).Should().Be(known);
}
