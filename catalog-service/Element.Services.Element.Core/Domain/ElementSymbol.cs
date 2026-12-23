using System.Diagnostics.CodeAnalysis;

namespace Element.Services.Element.Core.Domain;

/// <summary>
/// The symbol of an element as a caller or another service wrote it ("au", " AU ", "Au" are the same symbol).
/// Always one to three Latin letters, so a value of this type is safe to look up: text that cannot be a symbol never
/// reaches the database. Letters are compared without the culture of the machine; on a Turkish server "I" would
/// otherwise turn into "ı" and iodine could not be found.
/// </summary>
public readonly record struct ElementSymbol
{
    /// <summary>Length of the longest symbol there is: the systematic names of undiscovered elements, such as Uue.</summary>
    private const int MaxLength = 3;

    private readonly string? _key;

    private ElementSymbol(string key) => _key = key;

    /// <summary>The lower-case form two spellings of one symbol share; also what the database lookups compare with.</summary>
    public string Key => _key ?? string.Empty;

    /// <summary>Reads a symbol; false when the text cannot be one.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out ElementSymbol symbol)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxLength || !trimmed.All(char.IsAsciiLetter))
        {
            symbol = default;
            return false;
        }

        symbol = new ElementSymbol(trimmed.ToLowerInvariant());
        return true;
    }

    /// <summary>The symbol in <paramref name="text"/>; throws when the text cannot be one.</summary>
    public static ElementSymbol Parse(string text) =>
        TryParse(text, out var symbol) ? symbol : throw new FormatException($"'{text}' is not an element symbol.");

    public override string ToString() => Key;
}
