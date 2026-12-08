namespace AiService.Api.Editorial;

internal sealed class EditorialService(EditorialLibrary library, EditorialOllama modelClient)
{
    private const int MinimumWords = 30;

    public async Task<EditorialChatResponse> ChatAsync(EditorialChatRequest request, StoredDraft? draft, CancellationToken ct)
    {
        var message = request.Message?.Trim();
        if (string.IsNullOrEmpty(message) || message.Length > 4_000)
            throw new EditorialInputException("Câu hỏi phải có nội dung và tối đa 4.000 ký tự.");

        var history = (request.History ?? []).TakeLast(8)
            .Where(turn => turn is not null && turn.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(turn.Content))
            .Select(turn => turn with { Content = turn.Content[..Math.Min(2_000, turn.Content.Length)] }).ToArray();
        var followUpContext = history.LastOrDefault(turn => turn.Role == "user")?.Content ?? "";
        var draftText = draft is null ? null : new EditorialText(draft.Text);
        var snapshot = library.Snapshot;
        var question = new EditorialText(message.Length < 180 ? $"{message} {message} {followUpContext}" : message);
        var sources = snapshot.Retrieve(question, officialOnly: false, max: draft is null ? 8 : 4);
        if (draftText is not null)
        {
            sources = sources.Concat(snapshot.Retrieve(draftText, officialOnly: false, max: 12))
                .DistinctBy(passage => (passage.Source.Id, passage.FirstLine, passage.LastLine, passage.Text)).Take(12)
                .Select((passage, index) => passage with { Id = index + 1 }).ToArray();
        }
        var answer = await modelClient.CompleteAsync<ModelAnswer>(EditorialPrompts.Chat, new
        {
            question = message,
            history,
            draft = draftText is null ? null : new { fileName = draft!.Document.FileName, document = draftText.NumberedLines() },
            sources = ForModel(sources)
        }, EditorialPrompts.ChatSchema, 2_500, ct);
        var excerpts = draftText is null ? [] : VerifyDraftExcerpts(draftText, answer.DraftQuotes ?? []);
        return new EditorialChatResponse(answer.Answer, sources.Where(source => answer.SourceIds.Contains(source.Id)).ToArray(),
            draft?.Document, excerpts);
    }

    private static DraftExcerpt[] VerifyDraftExcerpts(EditorialText draft, string[] quotes)
    {
        var verified = new List<DraftExcerpt>();
        foreach (var quote in quotes.Where(quote => !string.IsNullOrWhiteSpace(quote) && quote.Length <= 2_000).Take(12))
        {
            var match = EditorialText.FindQuotes(draft.Value, quote).FirstOrDefault();
            if (match is not null)
                verified.Add(new DraftExcerpt(match.Value, draft.LineAt(match.Index), draft.LineAt(match.Index + match.Length - 1)));
        }
        return verified.Distinct().ToArray();
    }

    public async Task<EditorialReview> ReviewAsync(string text, string fileName, CancellationToken ct)
    {
        var document = new EditorialText(text);
        var snapshot = library.Snapshot;
        if (document.Tokens.Length < MinimumWords)
        {
            return new EditorialReview(fileName, 0,
            [
                new ArticleReview("Đoạn văn", 1, document.Lines.Length, "insufficient",
                    $"Đoạn có {document.Tokens.Length} từ. Cần ít nhất {MinimumWords} từ và đủ ngữ cảnh để nhận diện.",
                    "", "", [], "", [], [], [], null, OverlapChecker.Check(document, snapshot, [], ct))
            ]);
        }

        var sources = snapshot.Retrieve(document, officialOnly: true, max: 24);
        var input = new
        {
            fileName,
            document = document.NumberedLines(),
            officialSources = ForModel(sources)
        };
        var result = await modelClient.CompleteAsync<ModelReview>(EditorialPrompts.Review, input, EditorialPrompts.ReviewSchema, 14_000, ct);
        var articles = result.Articles;
        var reviewedAsWhole = !HasUsableBoundaries(articles, document.Lines.Length);
        if (reviewedAsWhole)
        {
            var whole = await modelClient.CompleteAsync<ModelArticle>(EditorialPrompts.ReviewWholeDocument, input,
                EditorialPrompts.WholeDocumentSchema, 14_000, ct);
            articles = [whole];
        }

        var reviews = new List<ArticleReview>(articles.Length);
        for (var i = 0; i < articles.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var model = articles[i];
            var firstLine = i == 0 ? 1 : model.StartLine;
            var lastLine = i + 1 < articles.Length ? articles[i + 1].StartLine - 1 : document.Lines.Length;
            var article = new EditorialText(string.Join('\n', document.Lines[(firstLine - 1)..lastLine]));
            var flat = EditorialText.Flat(article.Value);
            var insufficient = article.Tokens.Length < MinimumWords;
            var genre = insufficient ? "insufficient" : model.Genre;
            var genreReason = insufficient ? $"Bài có {article.Tokens.Length} từ. Cần thêm ngữ cảnh để nhận diện thể loại." : model.GenreReason;
            var comparisons = model.Comparisons.Where(item => EditorialText.HasQuote(flat, item.Quote) && !insufficient)
                .Select(item => VerifyComparison(item, sources, article, firstLine - 1)).OfType<Comparison>().ToArray();
            reviews.Add(new ArticleReview(model.Title, firstLine, lastLine, genre, genreReason, model.Topic, model.Summary, model.Arguments,
                model.Message, model.Positions.Where(item => EditorialText.HasQuote(flat, item.Quote)).ToArray(),
                model.Wording.Where(item => EditorialText.HasQuote(flat, item.Quote) &&
                    EditorialText.HasTokenPhrase(item.Quote, item.Term)).ToArray(),
                comparisons, model.Combat with
                {
                    Strong = model.Combat.Strong.Where(item => EditorialText.HasQuote(flat, item.Quote)).ToArray(),
                    Weak = model.Combat.Weak.Where(item => EditorialText.HasQuote(flat, item.Quote)).ToArray()
                }, OverlapChecker.Check(article, snapshot, model.Citations, ct)));
        }
        return new EditorialReview(fileName, sources.Length, reviews.ToArray(), reviewedAsWhole);
    }

    private static bool HasUsableBoundaries(ModelArticle[]? articles, int lineCount)
    {
        if (articles is not { Length: > 0 })
            return false;
        var previous = 1;
        foreach (var article in articles.Skip(1))
        {
            if (article.StartLine <= previous || article.StartLine > lineCount)
                return false;
            previous = article.StartLine;
        }
        return true;
    }

    private static Comparison? VerifyComparison(ModelComparison item, SourcePassage[] sources, EditorialText article, int lineOffset)
    {
        var source = sources.FirstOrDefault(passage => passage.Id == item.SourceId);
        if (source is null || string.IsNullOrWhiteSpace(item.SourceQuote))
            return null;

        var cited = EditorialText.FindQuotes(source.Text, item.SourceQuote).FirstOrDefault();
        var original = EditorialText.FindQuotes(article.Value, item.Quote).FirstOrDefault();
        if (cited is null || original is null)
            return null;

        var start = article.LineAt(original.Index);
        var end = article.LineAt(original.Index + original.Length - 1);
        var excerptStart = Math.Max(article.LineStarts[Math.Max(0, start - 2)], original.Index - 160);
        var excerptEnd = Math.Min(end < article.Lines.Length - 1 ? article.LineStarts[end + 1] : article.Value.Length,
            original.Index + original.Length + 160);
        var context = $"{item.Context} (dòng {start + lineOffset}–{end + lineOffset})\n{article.Slice(excerptStart, excerptEnd).Trim()}";
        var passageBody = new EditorialText(source.Text);
        return new Comparison(item.Level, original.Value, context, item.Reason, source with
        {
            Text = cited.Value,
            FirstLine = source.FirstLine + passageBody.LineAt(cited.Index) - 1,
            LastLine = source.FirstLine + passageBody.LineAt(cited.Index + cited.Length - 1) - 1
        });
    }

    private static object ForModel(SourcePassage[] sources) => sources.Select(passage => new
    {
        passage.Id,
        passage.Source.Title,
        passage.Source.Kind,
        passage.FirstLine,
        passage.LastLine,
        passage.Text
    }).ToArray();
}
