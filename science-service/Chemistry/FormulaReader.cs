using System.Text.RegularExpressions;

namespace Element.Science.Chemistry;

/// <summary>
/// Cursor over the text of one formula or equation. Unreadable text throws a <see cref="FormatException"/>
/// whose message is meant for the API caller: 1-based position, what was found, what was expected.
/// </summary>
internal sealed partial class FormulaReader(string input, Func<string, bool> isElement)
{
    private const int MaxAtoms = 1_000_000; // also the largest count, so count * atoms always fits a long
    private const int MaxNesting = 16;

    private const string Typographic = "₀₁₂₃₄₅₆₇₈₉⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻·•∙⋅*−–";
    private const string PlainText = "01234567890123456789+-.....--";
    private const string Superscripts = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻";

    // Replaced character by character: a position in _text is the same position in the input.
    private readonly string _text = string.Concat(input.Select(ToPlainText));
    private int _position;

    public bool AtEnd => _position >= _text.Length;

    public char Current => AtEnd ? '\0' : _text[_position];

    public bool AtCount => char.IsAsciiDigit(Current) && !IsSuperscript(_position);

    public bool AtSpecies => StartsSpecies(_position);

    /// <summary>Takes the token when it starts exactly here (its pattern begins with \G); null otherwise.</summary>
    public string? Take(Regex token)
    {
        var match = token.Match(_text, _position);
        if (!match.Success)
            return null;

        _position += match.Length;
        return match.Value;
    }

    public bool SkipBlanks()
    {
        var start = _position;
        while (Current == ' ')
            _position++;
        return _position > start;
    }

    /// <summary>Reads atoms, brackets, hydrate parts and the charge, and stops at the first character that is not part of them.</summary>
    public ChemicalFormula ReadFormula()
    {
        var start = _position;
        string? dotBetweenDigits = null;
        var atoms = ReadGroup(nesting: 0);
        while (true)
        {
            dotBetweenDigits ??= DecimalAround(_position);
            if (Take(HydrateDot()) == null)
                break;

            var multiplier = AtCount ? ReadCount() : 1;
            SkipBlanks();
            AddAtoms(atoms, ReadGroup(nesting: 0), multiplier);
        }

        var text = _text[start.._position].Replace(" ", "");
        var charge = ReadCharge(text);
        return new ChemicalFormula(text + ChargeText(text, charge), atoms, charge) { DotBetweenDigits = dotBetweenDigits };
    }

    /// <summary>Reads "e-" (also "e^-" and "e⁻"): no atoms, charge -1.</summary>
    public ChemicalFormula ReadElectron()
    {
        var start = _position++;
        if (ReadCharge("e") != -1)
            throw Fail("the electron is written e-", start);
        return new ChemicalFormula("e-", new Dictionary<string, long>(), -1);
    }

    public int ReadCount()
    {
        if (Current == '0')
            throw Fail("numbers start at 1 and have no leading zero (oxygen is the letter O)");

        var start = _position;
        var isSuperscript = IsSuperscript(start);
        var value = 0;
        while (char.IsAsciiDigit(Current) && IsSuperscript(_position) == isSuperscript)
        {
            value = value * 10 + (Current - '0');
            if (value > MaxAtoms)
                throw Fail($"numbers must not exceed {MaxAtoms}", start);
            _position++;
        }

        return value;
    }

    public FormatException Unexpected(string expected)
    {
        var found = Current switch
        {
            _ when AtEnd => "the end of the text",
            ' ' => "a blank (a '+' in a URL arrives as a blank, send it as %2B)",
            > ' ' and < '\x7f' => $"'{Current}'",
            _ => $"character U+{(int)input[_position]:X4}",
        };
        return Fail($"found {found}, expected {expected}");
    }

    public FormatException Fail(string reason, int? position = null) => new($"Position {(position ?? _position) + 1}: {reason}.");

    [GeneratedRegex(@"\G *\((?:s|l|g|aq)\)")]
    public static partial Regex StateLabel();

    [GeneratedRegex(@"\G *\. *")]
    private static partial Regex HydrateDot();

    // One bracket or symbol with a count (Fe2, [Fe(CN)6]4), or a count of two digits (SO42): a sign right after it may belong to the last digit.
    [GeneratedRegex(@"^(?:[A-Z][a-z]?|[\[({].*[\])}])[1-9]$|[0-9][1-9]$")]
    private static partial Regex CountOrCharge();

    private static char ToPlainText(char character)
    {
        var index = Typographic.IndexOf(character);
        if (index >= 0)
            return PlainText[index];
        return char.IsWhiteSpace(character) ? ' ' : character;
    }

    private bool IsSuperscript(int position) => position < input.Length && Superscripts.Contains(input[position]);

    private bool StartsSpecies(int position) => position < _text.Length && _text[position] switch
    {
        '[' or '{' => true,
        '(' => !StateLabel().IsMatch(_text, position),
        var character => char.IsAsciiLetterOrDigit(character) && !IsSuperscript(position),
    };

    private Dictionary<string, long> ReadGroup(int nesting)
    {
        var atoms = new Dictionary<string, long>();
        while (true)
        {
            Dictionary<string, long> part;
            if (char.IsAsciiLetterUpper(Current))
                part = new() { [ReadSymbol()] = 1 };
            else if (Current is '(' or '[' or '{' && StartsSpecies(_position))
                part = ReadBracket(nesting + 1);
            else
                break;

            AddAtoms(atoms, part, ReadCountAfterPart());
        }

        if (atoms.Count == 0)
            throw Unexpected("an element symbol (capital first letter: Co is cobalt, CO carbon monoxide) or an opening bracket");
        return atoms;
    }

    // A count of 1 is never written, so "Cu1.8S" is a decimal number and not Cu1 with a hydrate dot: the mass of Cu·8S would be a wrong answer.
    private int ReadCountAfterPart()
    {
        if (!AtCount)
            return 1;

        var start = _position;
        var count = ReadCount();
        if (count == 1 && DecimalAround(_position) is { } number)
            throw Fail($"'{number}' looks like a decimal number, but counts are whole numbers; leave out the 1 if the dot is a hydrate dot", start);
        return count;
    }

    // "4.5" when there is a plain dot at this position with digits right before and after it: "·" and " . " cannot be meant as a decimal point.
    private string? DecimalAround(int position)
    {
        if (position >= input.Length || input[position] != '.')
            return null;

        int start = position, end = position + 1;
        while (start > 0 && char.IsAsciiDigit(_text[start - 1]))
            start--;
        while (end < _text.Length && char.IsAsciiDigit(_text[end]))
            end++;
        return start < position && end > position + 1 ? input[start..end] : null;
    }

    private string ReadSymbol()
    {
        var hasSecondLetter = _position + 1 < _text.Length && char.IsAsciiLetterLower(_text[_position + 1]);
        var symbol = _text.Substring(_position, hasSecondLetter ? 2 : 1);
        if (symbol is "D" or "T")
            throw Fail($"'{symbol}' is an isotope of hydrogen, isotopes are not supported: write H");
        if (!isElement(symbol))
            throw Fail($"'{symbol}' is not an element symbol");

        _position += symbol.Length;
        return symbol;
    }

    // Recursion is bounded by MaxNesting.
    private Dictionary<string, long> ReadBracket(int nesting)
    {
        if (nesting > MaxNesting)
            throw Fail($"brackets are nested deeper than {MaxNesting} levels");

        var start = _position;
        var opening = Current;
        var closing = opening switch { '(' => ')', '[' => ']', _ => '}' };
        _position++;
        var atoms = ReadGroup(nesting);
        if (Current != closing)
            throw Unexpected($"'{closing}' to close the '{opening}' at position {start + 1}");

        _position++;
        return atoms;
    }

    private void AddAtoms(Dictionary<string, long> atoms, Dictionary<string, long> part, int multiplier)
    {
        foreach (var (symbol, count) in part)
            atoms[symbol] = atoms.GetValueOrDefault(symbol) + count * multiplier;
        if (atoms.Values.Sum() > MaxAtoms)
            throw Fail($"a formula must not hold more than {MaxAtoms} atoms", _position - 1);
    }

    // Raised charges (^2-, ²⁻) are always charges. A bare '+' is one unless a species follows directly (Fe+O2),
    // and a bare '-' unless it starts an arrow (Fe->).
    private int ReadCharge(string formula)
    {
        var isRaised = Current == '^' || IsSuperscript(_position);
        if (!isRaised)
        {
            var isSign = Current == '+' && !StartsSpecies(_position + 1)
                || Current == '-' && _text.ElementAtOrDefault(_position + 1) != '>';
            if (!isSign)
                return 0;
            if (char.IsAsciiDigit(input[_position - 1]) && CountOrCharge().IsMatch(formula))
                throw Fail($"'{formula}{Current}' can be read in two ways: write {formula[..^1]}^{formula[^1]}{Current} or {formula}^{Current}");
        }

        if (Current == '^')
            _position++;
        var size = char.IsAsciiDigit(Current) ? ReadCount() : 1;
        if (Current is not ('+' or '-'))
            throw Unexpected("the sign of the charge, as in ^2+ or ^2-");
        return _text[_position++] == '+' ? size : -size;
    }

    // The caret after a digit keeps count and charge apart (NH4^+), so the text can be sent back unchanged.
    private static string ChargeText(string formula, int charge)
    {
        if (charge == 0)
            return "";

        var sign = charge > 0 ? "+" : "-";
        if (Math.Abs(charge) > 1)
            return $"^{Math.Abs(charge)}{sign}";
        return char.IsAsciiDigit(formula[^1]) ? "^" + sign : sign;
    }
}
