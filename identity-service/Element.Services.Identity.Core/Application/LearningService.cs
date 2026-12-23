using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What sending learning progress came to.</summary>
public abstract record MergeProgressOutcome
{
    private MergeProgressOutcome()
    {
    }

    /// <summary><paramref name="Progress"/> is everything the account has now, from all of its devices.</summary>
    public sealed record Merged(LearningProgress Progress) : MergeProgressOutcome;

    /// <summary>A list is missing or names something the catalogue does not have.</summary>
    public sealed record NotInCatalogue : MergeProgressOutcome;

    /// <summary>The account was deleted while the request was on its way.</summary>
    public sealed record AccountGone : MergeProgressOutcome;
}

/// <summary>Learning progress that follows a user across devices.</summary>
public sealed class LearningService(ILearningRepository learning, IAccounts accounts, LearningCatalogue catalogue, ITransactions transactions)
{
    public async Task<LearningProgress> ReadAsync(Guid userId, CancellationToken ct) =>
        LearningProgress.FromAchievements(await learning.AchievementsOfAsync(userId, ct));

    /// <summary>
    /// Adds what a device knows; nothing is ever taken away, so devices may send in any order and as often as
    /// they like. The account lock makes them take turns: a lesson is judged by discoveries that are stored.
    /// </summary>
    public async Task<MergeProgressOutcome> MergeAsync(
        Guid userId, IReadOnlyCollection<string>? discoveries, IReadOnlyCollection<string>? lessons, CancellationToken ct)
    {
        if (discoveries is null || lessons is null || !catalogue.Knows(discoveries, lessons))
        {
            return new MergeProgressOutcome.NotInCatalogue();
        }

        await using var transaction = await transactions.BeginAsync(ct);
        if (await accounts.LockAsync(userId) is null)
        {
            return new MergeProgressOutcome.AccountGone();
        }

        var progress = await ReadAsync(userId, ct);
        var earned = progress.Merge(discoveries, lessons, catalogue);
        await learning.AddAsync(userId, earned, ct);
        await transaction.CommitAsync(ct);
        return new MergeProgressOutcome.Merged(progress);
    }
}
