using System.Text.RegularExpressions;

namespace AiService.Api.Editorial;

internal sealed partial class EditorialText
{
    public EditorialText(string value)
    {
        Value = value.Normalize().Replace("\r\n", "\n").Replace('\r', '\n');
        Lines = Value.Split('\n');
        Tokens = Words().Matches(Value).Select(match =>
            new TextWord(match.Value.ToLowerInvariant(), match.Index, match.Index + match.Length)).ToArray();
        LineStarts = new int[Lines.Length];
        for (var i = 1; i < Lines.Length; i++)
            LineStarts[i] = LineStarts[i - 1] + Lines[i - 1].Length + 1;
    }

    public string Value { get; }
    public string[] Lines { get; }
    public TextWord[] Tokens { get; }
    public int[] LineStarts { get; }

    public int LineAt(int offset)
    {
        var index = Array.BinarySearch(LineStarts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    public string Slice(int start, int end) => Value[start..end];

    public string NumberedLines() => string.Join('\n', Lines.Select((line, i) => $"{i + 1}: {line}"));

    public static string Flat(string value) => Spaces().Replace(value.Normalize(), " ").Trim();

    public static bool HasQuote(string flatText, string? quote) =>
        !string.IsNullOrWhiteSpace(quote) && flatText.Contains(Flat(quote), StringComparison.Ordinal);

    public static MatchCollection FindQuotes(string text, string quote)
    {
        var words = Flat(quote).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pattern = string.Join(@"\s+", words.Select(Regex.Escape));
        return Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    public static bool HasTokenPhrase(string text, string phrase)
    {
        var tokens = TokenString(text);
        var phraseTokens = TokenString(phrase);
        return phraseTokens.Length > 0 &&
            $" {tokens} ".Contains($" {phraseTokens} ", StringComparison.Ordinal);
    }

    private static string TokenString(string text) =>
        string.Join(' ', Words().Matches(text.Normalize()).Select(match => match.Value.ToLowerInvariant()));

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}

internal readonly record struct TextWord(string Key, int Start, int End);
