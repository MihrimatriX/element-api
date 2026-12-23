using System.Globalization;
using System.Text;

namespace Element.Shared.Text;

/// <summary>
/// The form in which the v1 searches compare text: lower-case, the Turkish İ and ı as i, no accents. "iyot" finds
/// "İyot" and "gumus" finds "Gümüş". Both sides of a comparison are folded.
/// </summary>
/// <remarks>
/// catalog-service compiles this file into its Core project, which references no library; there it is internal, so
/// whoever references both sees one class.
/// </remarks>
#if COMPILED_INTO_DOMAIN
internal
#else
public
#endif
static class SearchText
{
    /// <summary>Folds <paramref name="text"/>, whatever a caller typed: it never throws, and does not depend on the culture of the server.</summary>
    public static string Fold(string text)
    {
        // İ first: invariant lower-casing leaves it alone, and without its dot it would become a capital I.
        var lower = text.Replace('İ', 'i').ToLowerInvariant().Replace('ı', 'i');
        return string.Concat(Decompose(lower).Where(character =>
            CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
    }

    private static string Decompose(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            // U+FFFE or half a surrogate pair, e.g. from ?q=%EF%BF%BE. No name contains them, so as it is it finds nothing.
            return text;
        }
    }
}
