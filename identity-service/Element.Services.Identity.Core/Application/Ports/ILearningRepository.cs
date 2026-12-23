namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Stored achievements. Each one is a row of its own, so storing one can never overwrite another.</summary>
public interface ILearningRepository
{
    /// <summary>The names of everything the account has achieved.</summary>
    Task<IReadOnlyList<string>> AchievementsOfAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Stores achievements; one that is already there stays as it is.</summary>
    Task AddAsync(Guid userId, IReadOnlyCollection<string> achievements, CancellationToken ct = default);
}
