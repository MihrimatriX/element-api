namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// What there is to learn: the compounds that can be discovered and, for every lesson, the discoveries it is
/// made of. Progress is only accepted for entries of this catalogue, so a client cannot store made-up achievements.
/// </summary>
public sealed class LearningCatalogue(IReadOnlySet<string> discoveries, IReadOnlyDictionary<string, IReadOnlyList<string>> lessons)
{
    /// <summary>True when every entry exists and neither list is longer than the catalogue itself.</summary>
    public bool Knows(IReadOnlyCollection<string?> claimedDiscoveries, IReadOnlyCollection<string?> claimedLessons) =>
        claimedDiscoveries.Count <= discoveries.Count
        && claimedLessons.Count <= lessons.Count
        && claimedDiscoveries.All(slug => slug is not null && discoveries.Contains(slug))
        && claimedLessons.All(lesson => lesson is not null && lessons.ContainsKey(lesson));

    /// <summary>The discoveries a known lesson requires.</summary>
    public IReadOnlyList<string> RequirementsOf(string lesson) => lessons[lesson];
}
