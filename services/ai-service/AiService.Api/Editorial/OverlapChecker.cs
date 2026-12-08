using System.Text.RegularExpressions;

namespace AiService.Api.Editorial;

internal static partial class OverlapChecker
{
    private const int RunLength = 8;
    private const int CandidateBudget = 250_000;
    private const int TokenComparisonBudget = 5_000_000;
    private const ulong Factor = 1099511628211;
    private static readonly ulong Removal = Enumerable.Repeat(Factor, RunLength - 1)
        .Aggregate(1UL, (power, factor) => unchecked(power * factor));

    public static OverlapReview Check(EditorialText article, LibrarySnapshot library, IEnumerable<AttributedQuote> candidates, CancellationToken ct)
    {
        var words = article.Tokens;
        var credited = new bool[words.Length];
        var citationMarkers = new string?[words.Length];
        var verified = VerifyCitations(article, candidates, credited, citationMarkers);
        var matched = new bool[words.Length];
        var matches = new Dictionary<int, MatchSpan>();
        var positions = Fingerprints(words).Select((hash, index) => (hash, index))
            .ToLookup(item => item.hash, item => item.index);
        var budget = CandidateBudget;
        var comparisons = TokenComparisonBudget;

        foreach (var source in library.Sources)
        {
            ct.ThrowIfCancellationRequested();
            var sourceWords = source.Body.Tokens;
            for (var at = 0; at < source.Fingerprints.Length && budget > 0 && comparisons > 0; at++)
            {
                if ((at & 4095) == 0)
                    ct.ThrowIfCancellationRequested();
                foreach (var start in positions[source.Fingerprints[at]])
                {
                    budget--;
                    if (start > 0 && at > 0 && words[start - 1].Key == sourceWords[at - 1].Key)
                    {
                        if (budget == 0) break;
                        continue;
                    }

                    var length = 0;
                    while (comparisons > 0 && start + length < words.Length && at + length < sourceWords.Length &&
                           words[start + length].Key == sourceWords[at + length].Key)
                    {
                        length++;
                        comparisons--;
                    }
                    if (length >= RunLength)
                    {
                        Array.Fill(matched, true, start, length);
                        if (!matches.TryGetValue(start, out var existing) || existing.Length < length)
                            matches[start] = new MatchSpan(source, start, at, length);
                    }
                    if (budget == 0 || comparisons == 0)
                        break;
                }
            }
            if (budget == 0 || comparisons == 0)
                break;
        }

        foreach (var span in matches.Values)
        {
            var start = words[span.Start].Start;
            var end = words[span.Start + span.Length - 1].End;
            var before = article.Value[Math.Max(article.LineStarts[article.LineAt(start) - 1], start - 180)..start];
            var nextLine = article.Value.IndexOf('\n', end);
            var after = article.Value[end..Math.Min(nextLine >= 0 ? nextLine : article.Value.Length, end + 180)];
            var title = span.Source.Info.Title;
            var url = span.Source.Info.Url;
            var marker = url is not null && (before.Contains(url, StringComparison.Ordinal) || after.Contains(url, StringComparison.Ordinal))
                ? url
                : title.Length >= 12 && (MentionsSource(before, title) || MentionsSource(after, title))
                    ? title : null;
            if (marker is null || credited.AsSpan(span.Start, span.Length).Contains(true))
                continue;
            Array.Fill(credited, true, span.Start, span.Length);
            Array.Fill(citationMarkers, marker, span.Start, span.Length);
        }

        var reported = new List<TextMatch>();
        var farthest = 0;
        foreach (var span in matches.Values.OrderBy(span => span.Start))
        {
            ct.ThrowIfCancellationRequested();
            if (span.Start + span.Length <= farthest)
                continue;
            var articleStart = Math.Max(farthest, span.Start);
            var articleEnd = span.Start + span.Length;
            farthest = articleEnd;
            var body = span.Source.Body;
            while (articleStart < articleEnd)
            {
                var creditedRun = credited[articleStart];
                var runEnd = articleStart + 1;
                while (runEnd < articleEnd && credited[runEnd] == creditedRun)
                    runEnd++;

                var sourceStart = body.Tokens[span.SourceStart + articleStart - span.Start].Start;
                var sourceEnd = body.Tokens[span.SourceStart + runEnd - span.Start - 1].End;
                var marker = creditedRun
                    ? string.Join(", ", citationMarkers.AsSpan(articleStart, runEnd - articleStart).ToArray().Distinct())
                    : null;
                reported.Add(new TextMatch(article.Slice(words[articleStart].Start, words[runEnd - 1].End),
                    body.Slice(sourceStart, sourceEnd), span.Source.Info, body.LineAt(sourceStart), body.LineAt(sourceEnd - 1), marker));
                articleStart = runEnd;
            }
        }

        var creditedCount = credited.Count(value => value);
        var uncreditedCount = Enumerable.Range(0, words.Length).Count(i => matched[i] && !credited[i]);
        decimal Percent(int count) => words.Length == 0 ? 0 : Math.Round(100m * count / words.Length, 2);
        var thresholds = library.Thresholds;
        return new OverlapReview(words.Length, library.Sources.Length, Percent(creditedCount),
            library.Sources.Length == 0 ? null : Percent(uncreditedCount), thresholds,
            creditedCount * 100m > thresholds.CitedPercent * words.Length,
            uncreditedCount * 100m > thresholds.UncreditedPercent * words.Length,
            reported.ToArray(), verified, ResultsLimited: false, SearchIncomplete: budget == 0 || comparisons == 0);
    }

    public static ulong[] Fingerprints(TextWord[] words)
    {
        if (words.Length < RunLength)
            return [];
        var hashes = new ulong[words.Length - RunLength + 1];
        ulong value = 0;
        for (var i = 0; i < words.Length; i++)
        {
            if (i >= RunLength)
                value = unchecked(value - Key(words[i - RunLength]) * Removal);
            value = unchecked(value * Factor + Key(words[i]));
            if (i >= RunLength - 1)
                hashes[i - RunLength + 1] = value;
        }
        return hashes;
    }

    private static uint Key(TextWord word) => unchecked((uint)StringComparer.Ordinal.GetHashCode(word.Key));

    private static AttributedQuote[] VerifyCitations(EditorialText article, IEnumerable<AttributedQuote> candidates,
        bool[] credited, string?[] markers)
    {
        var result = new List<AttributedQuote>();
        var text = article.Value;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Quote) || string.IsNullOrWhiteSpace(candidate.Marker))
                continue;
            var marker = EditorialText.Flat(candidate.Marker);
            var quote = EditorialText.Flat(candidate.Quote);
            if (marker.Length is < 3 or > 350 || quote.Length < 8 || quote.Contains(marker, StringComparison.Ordinal) ||
                (!marker.Any(char.IsLetter) && !NumberedReference().IsMatch(marker)) ||
                (!marker.Any(char.IsLetter) && !article.Lines.Any(line => line.TrimStart().StartsWith(marker, StringComparison.Ordinal) &&
                    line.TrimStart()[marker.Length..].Any(char.IsLetter))))
                continue;

            var creditedQuote = false;
            foreach (Match match in EditorialText.FindQuotes(text, quote))
            {
                if ((match.Index > 0 && char.IsLetterOrDigit(text[match.Index - 1]) && char.IsLetterOrDigit(match.Value[0])) ||
                    (match.Index + match.Length < text.Length && char.IsLetterOrDigit(text[match.Index + match.Length]) &&
                     char.IsLetterOrDigit(match.Value[^1])))
                    continue;
                var before = EditorialText.Flat(text[Math.Max(0, match.Index - 180)..match.Index]);
                var after = EditorialText.Flat(text[(match.Index + match.Length)..Math.Min(text.Length, match.Index + match.Length + 180)]);
                if (!before.Contains(marker, StringComparison.Ordinal) && !after.Contains(marker, StringComparison.Ordinal))
                    continue;
                for (var i = 0; i < article.Tokens.Length; i++)
                {
                    var word = article.Tokens[i];
                    if (word.Start >= match.Index && word.End <= match.Index + match.Length)
                    {
                        credited[i] = true;
                        markers[i] = marker;
                        creditedQuote = true;
                    }
                }
            }
            if (creditedQuote)
                result.Add(new AttributedQuote(quote, marker));
        }
        return result.Distinct().ToArray();
    }

    [GeneratedRegex(@"^\[\d{1,3}\]$")]
    private static partial Regex NumberedReference();

    private static bool MentionsSource(string context, string title) =>
        EditorialText.HasTokenPhrase(context, title) &&
        (EditorialText.HasTokenPhrase(context, "nguồn") || EditorialText.HasTokenPhrase(context, "theo") ||
         EditorialText.HasTokenPhrase(context, "trích"));

    private sealed record MatchSpan(IndexedSource Source, int Start, int SourceStart, int Length);
}
