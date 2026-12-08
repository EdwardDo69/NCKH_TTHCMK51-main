namespace AiService.Api.Editorial;

public sealed record SourceInfo(
    Guid Id, string Title, string FileName, string Kind, string? Url, long Size, DateTimeOffset IndexedAt, long ViewCount = 0);
public sealed record SourcePassage(int Id, SourceInfo Source, int FirstLine, int LastLine, string Text);
public sealed record ReviewThresholds(decimal CitedPercent, decimal UncreditedPercent);
public sealed record SourceLibrary(SourceInfo[] Sources, ReviewThresholds Thresholds);
public sealed record SourceDocument(string Title, string Text, long? ViewCount = null);
public sealed record SourceTitleUpdate(string? Title);
public sealed record EditorialChatRequest(string Message, EditorialTurn[]? History, Guid? DocumentId = null,
    bool SaveConversation = false, Guid? ConversationId = null);
public sealed record EditorialTurn(string Role, string Content);
public sealed record DraftDocument(Guid Id, string FileName, bool HasOriginal = false);
public sealed record DraftExcerpt(string Text, int FirstLine, int LastLine);
public sealed record EditorialChatResponse(string Answer, SourcePassage[] Sources, DraftDocument? Document,
    DraftExcerpt[] DraftExcerpts, ConversationInfo? Conversation = null);

public sealed record ConversationInfo(Guid Id, string Title, DateTimeOffset UpdatedAt);
public sealed record ConversationExchange(string Message, EditorialChatResponse? Chat, EditorialReview? Review);
public sealed record EditorialConversation(ConversationInfo Info, List<ConversationExchange> Exchanges);

public sealed record Position(string Kind, string Quote, string Explanation);
public sealed record Wording(string Quote, string Term, string Impact);
public sealed record EvidenceNote(string Quote, string Comment);
public sealed record CombatReview(string Issue, string Rebuttal, string Evidence, EvidenceNote[] Strong, EvidenceNote[] Weak);
public sealed record Comparison(string Level, string Quote, string Context, string Reason, SourcePassage Basis);
public sealed record TextMatch(string Quote, string SourceQuote, SourceInfo Source, int SourceFirstLine, int SourceLastLine,
    string? Citation);
public sealed record AttributedQuote(string Quote, string Marker);
public sealed record OverlapReview(
    int WordCount, int SourceCount, decimal CitedPercent, decimal? UncreditedPercent,
    ReviewThresholds Thresholds, bool CitedWarning, bool UncreditedWarning,
    TextMatch[] Matches, AttributedQuote[] Citations, bool ResultsLimited, bool SearchIncomplete);
public sealed record ArticleReview(
    string Title, int StartLine, int EndLine, string Genre, string GenreReason,
    string Topic, string Summary, string[] Arguments, string Message, Position[] Positions, Wording[] Wording,
    Comparison[] Comparisons, CombatReview? Combat, OverlapReview Overlap);
public sealed record EditorialReview(string FileName, int OfficialPassagesUsed, ArticleReview[] Articles,
    bool ReviewedAsWhole = false, DraftDocument? Document = null, ConversationInfo? Conversation = null);

internal sealed record ModelAnswer(string Answer, int[] SourceIds, string[]? DraftQuotes = null);
internal sealed record ModelReview(ModelArticle[] Articles);
internal sealed record ModelArticle(
    string Title, int StartLine, string Genre, string GenreReason, string Topic, string Summary, string[] Arguments,
    string Message, Position[] Positions, Wording[] Wording, ModelComparison[] Comparisons, CombatReview Combat,
    AttributedQuote[] Citations);
internal sealed record ModelComparison(string Level, string Quote, string Context, string Reason, int SourceId, string SourceQuote);

public sealed class EditorialInputException(string message) : Exception(message);
