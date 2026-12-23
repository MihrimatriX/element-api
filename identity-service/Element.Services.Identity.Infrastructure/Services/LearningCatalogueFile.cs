using System.Text.Json;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// Reads the learning catalogue from <c>Data/known-compounds.json</c> and <c>Data/lessons.json</c> next to the
/// binary. Both are the web app's own files (web-app/src/data), copied into the image by the API project.
/// science-service/Data/scientific-compounds.json is the catalogue of the science API and not a second allowlist.
/// </summary>
public static class LearningCatalogueFile
{
    /// <summary>The bundled catalogue; throws when a file is missing or malformed.</summary>
    public static LearningCatalogue Load()
    {
        using var compounds = Read("known-compounds.json");
        using var lessons = Read("lessons.json");
        return new LearningCatalogue(
            compounds.RootElement.EnumerateArray()
                .Select(compound => compound.GetProperty("slug").GetString()!)
                .ToHashSet(StringComparer.Ordinal),
            lessons.RootElement.EnumerateArray().ToDictionary(
                lesson => lesson.GetProperty("id").GetString()!,
                IReadOnlyList<string> (lesson) => [.. lesson.GetProperty("discoveries").EnumerateArray().Select(slug => slug.GetString()!)],
                StringComparer.Ordinal));
    }

    private static JsonDocument Read(string fileName) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", fileName)));
}
