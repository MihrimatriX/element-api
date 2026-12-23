using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>Everything this service keeps about one person. Keys appear with their masked form only.</summary>
public sealed record AccountExport(
    DateTimeOffset ExportedAt,
    Account Account,
    IReadOnlyList<string> Achievements,
    IReadOnlyList<ApiKey> ApiKeys,
    IReadOnlyList<WebhookSubscription> Webhooks);

/// <summary>Collects the data of an account for its owner.</summary>
public sealed class AccountExportService(
    IAccounts accounts,
    ILearningRepository learning,
    IApiKeyRepository keys,
    IWebhookRepository webhooks,
    TimeProvider clock)
{
    /// <summary>Null when the account no longer exists.</summary>
    public async Task<AccountExport?> ExportAsync(Guid userId)
    {
        var account = await accounts.FindAsync(userId);
        return account is null
            ? null
            : new AccountExport(
                clock.GetUtcNow(),
                account,
                await learning.AchievementsOfAsync(userId),
                await keys.ListAsync(userId),
                await webhooks.ListAsync(userId));
    }
}
