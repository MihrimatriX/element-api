using Element.Services.Identity.Core.Application;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

public class LearningServiceTests
{
    private readonly IdentityWorld _world = new();

    [Fact]
    public async Task Merging_locks_the_account_stores_what_is_new_and_returns_everything()
    {
        var account = _world.Accounts.Add();
        _world.Learning.Achievements.Add("discovery:co2");

        var outcome = await MergeAsync(account.Id, ["h2o"], ["air"]);

        var progress = outcome.Should().BeOfType<MergeProgressOutcome.Merged>().Which.Progress;
        progress.Discoveries.Should().Equal("co2", "h2o");
        progress.Lessons.Should().Equal("air");
        _world.Learning.Achievements.Should().Equal("discovery:co2", "discovery:h2o", "lesson:air");
        _world.Journal.Should().Equal("begin", "lock", "commit");
    }

    [Fact]
    public async Task Made_up_or_missing_progress_is_refused_before_the_database_is_asked()
    {
        var account = _world.Accounts.Add();

        (await MergeAsync(account.Id, ["unobtainium"], [])).Should().BeOfType<MergeProgressOutcome.NotInCatalogue>();
        (await MergeAsync(account.Id, null, [])).Should().BeOfType<MergeProgressOutcome.NotInCatalogue>();
        (await MergeAsync(account.Id, [], null)).Should().BeOfType<MergeProgressOutcome.NotInCatalogue>();

        _world.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task A_deleted_account_keeps_no_progress()
    {
        (await MergeAsync(Guid.NewGuid(), ["h2o"], [])).Should().BeOfType<MergeProgressOutcome.AccountGone>();

        _world.Learning.Achievements.Should().BeEmpty();
    }

    private Task<MergeProgressOutcome> MergeAsync(Guid userId, string[]? discoveries, string[]? lessons) =>
        _world.LearningService(LearningProgressTests.Catalogue).MergeAsync(userId, discoveries, lessons, CancellationToken.None);
}
