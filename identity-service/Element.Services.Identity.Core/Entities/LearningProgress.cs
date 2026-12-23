namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// What one account has discovered and finished. Progress only grows: merging what a device knows adds to it and
/// never takes anything away, and a lesson counts once every discovery it requires is there.
/// </summary>
public sealed class LearningProgress
{
    // The name an achievement is stored (and exported) under.
    private const string DiscoveryPrefix = "discovery:";
    private const string LessonPrefix = "lesson:";

    private readonly HashSet<string> _discoveries;
    private readonly HashSet<string> _lessons;

    private LearningProgress(IEnumerable<string> discoveries, IEnumerable<string> lessons)
    {
        _discoveries = [.. discoveries];
        _lessons = [.. lessons];
    }

    /// <summary>Slugs of the discovered compounds, in order.</summary>
    public string[] Discoveries => [.. _discoveries.Order()];

    /// <summary>Ids of the finished lessons, in order.</summary>
    public string[] Lessons => [.. _lessons.Order()];

    /// <summary>Progress from the names of its stored achievements.</summary>
    public static LearningProgress FromAchievements(IReadOnlyCollection<string> names) =>
        new(NamesAfter(DiscoveryPrefix, names), NamesAfter(LessonPrefix, names));

    /// <summary>
    /// Adds what a device knows and returns the names of the achievements that are new. A claimed lesson whose
    /// discoveries are not all there yet is left out. Only call it with entries the catalogue
    /// <see cref="LearningCatalogue.Knows">knows</see>.
    /// </summary>
    public IReadOnlyList<string> Merge(IEnumerable<string> discoveries, IEnumerable<string> lessons, LearningCatalogue catalogue)
    {
        var earned = new List<string>();
        // Discoveries first: a device usually sends a lesson together with the discovery that finished it.
        foreach (var slug in discoveries)
        {
            if (_discoveries.Add(slug))
            {
                earned.Add(DiscoveryPrefix + slug);
            }
        }

        foreach (var lesson in lessons)
        {
            if (catalogue.RequirementsOf(lesson).All(_discoveries.Contains) && _lessons.Add(lesson))
            {
                earned.Add(LessonPrefix + lesson);
            }
        }

        return earned;
    }

    private static IEnumerable<string> NamesAfter(string prefix, IEnumerable<string> names) =>
        names.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Select(name => name[prefix.Length..]);
}
