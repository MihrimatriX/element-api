using Element.Services.Identity.Core.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// Achievements in ASP.NET Identity's <c>AspNetUserTokens</c>: one row each, whose key is the account and the
/// name, so the same achievement cannot be there twice and storing one never overwrites another.
/// </summary>
public sealed class LearningRepository(IdentityAppDbContext database) : ILearningRepository
{
    /// <summary>LoginProvider value that marks learning rows in the table.</summary>
    private const string TokenProvider = "ElementLearning.v1";

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> AchievementsOfAsync(Guid userId, CancellationToken ct = default) =>
        await database.UserTokens
            .AsNoTracking()
            .Where(token => token.UserId == userId && token.LoginProvider == TokenProvider)
            .Select(token => token.Name)
            .ToListAsync(ct);

    /// <inheritdoc />
    public Task AddAsync(Guid userId, IReadOnlyCollection<string> achievements, CancellationToken ct = default)
    {
        var names = achievements.ToArray();
        return names.Length == 0
            ? Task.CompletedTask
            : database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AspNetUserTokens" ("UserId", "LoginProvider", "Name", "Value")
                SELECT {userId}, {TokenProvider}, name, '1' FROM unnest({names}) AS name
                ON CONFLICT DO NOTHING
                """, ct);
    }
}
