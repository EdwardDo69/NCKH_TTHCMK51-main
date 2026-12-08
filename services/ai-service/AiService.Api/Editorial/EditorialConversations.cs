using System.Text.Json;
using Shared.Infrastructure.Common;

namespace AiService.Api.Editorial;

internal sealed class EditorialConversations(IConfiguration configuration, IWebHostEnvironment environment)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root = configuration["Editorial:ConversationPath"]
        ?? Path.Combine(configuration["Editorial:StoragePath"] ?? Path.Combine(environment.ContentRootPath, "uploads"), "conversations");
    private readonly SemaphoreSlim _writes = new(1);

    public async Task<ConversationInfo[]> ListAsync(Guid userId, CancellationToken ct)
    {
        var folder = UserFolder(userId);
        if (!Directory.Exists(folder)) return [];

        var summaries = new List<ConversationInfo>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (await ReadAsync(path, ct) is { } saved) summaries.Add(saved.Conversation.Info);
        }
        return summaries.OrderByDescending(info => info.UpdatedAt).ToArray();
    }

    public async Task<StoredConversation> GetAsync(Guid userId, Guid id, CancellationToken ct) =>
        await ReadAsync(ConversationPath(userId, id), ct) ??
        throw new NotFoundException("Cuộc trò chuyện đã bị xoá hoặc không tồn tại.");

    public async Task<StoredDraft> GetDocumentAsync(Guid userId, Guid id, Guid documentId, CancellationToken ct)
    {
        var conversation = await GetAsync(userId, id, ct);
        return conversation.Drafts.GetValueOrDefault(documentId)
            ?? throw new NotFoundException("Không tìm thấy tài liệu trong cuộc trò chuyện.");
    }

    public async Task<byte[]> ReadOriginalAsync(Guid userId, Guid id, Guid documentId, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllBytesAsync(Path.Combine(DocumentFolder(userId, id), documentId.ToString("N")), ct);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NotFoundException("Không tìm thấy tệp gốc.");
        }
    }

    public async Task<ConversationInfo> AppendAsync(Guid userId, Guid? conversationId,
        ConversationExchange exchange, StoredDraft? draft, CancellationToken ct)
    {
        await _writes.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var saved = conversationId is Guid id
                ? await GetAsync(userId, id, ct)
                : new StoredConversation(new EditorialConversation(new ConversationInfo(Guid.NewGuid(),
                    GetTitle(exchange.Message), now), []), []);
            saved.Conversation.Exchanges.Add(exchange);
            var added = draft is not null && saved.Drafts.TryAdd(draft.Document.Id, draft with { Original = null });
            var info = saved.Conversation.Info with { UpdatedAt = now };
            var updated = saved with { Conversation = saved.Conversation with { Info = info } };
            await SaveAsync(userId, updated, added ? draft : null, ct);
            return info;
        }
        finally
        {
            _writes.Release();
        }
    }

    public async Task<DraftDocument> RestoreOriginalAsync(Guid userId, Guid id, Guid documentId, byte[] content, CancellationToken ct)
    {
        await _writes.WaitAsync(ct);
        try
        {
            var saved = await GetAsync(userId, id, ct);
            var draft = saved.Drafts.GetValueOrDefault(documentId)
                ?? throw new NotFoundException("Không tìm thấy tài liệu trong cuộc trò chuyện.");
            if (draft.Document.HasOriginal) return draft.Document;

            var restored = draft.Document with { HasOriginal = true };
            saved.Drafts[documentId] = draft with { Document = restored };
            var exchanges = saved.Conversation.Exchanges;
            for (var i = 0; i < exchanges.Count; i++)
            {
                var exchange = exchanges[i];
                if (exchange.Chat?.Document?.Id == documentId)
                    exchanges[i] = exchange with { Chat = exchange.Chat with { Document = restored } };
                if (exchange.Review?.Document?.Id == documentId)
                    exchanges[i] = exchange with { Review = exchange.Review with { Document = restored } };
            }
            var updated = saved with { Conversation = saved.Conversation with
            {
                Info = saved.Conversation.Info with { UpdatedAt = DateTimeOffset.UtcNow },
            } };
            await SaveAsync(userId, updated, new StoredDraft(restored, draft.Text, content), ct);
            return restored;
        }
        finally
        {
            _writes.Release();
        }
    }

    private async Task SaveAsync(Guid userId, StoredConversation saved, StoredDraft? originalDraft, CancellationToken ct)
    {
        Directory.CreateDirectory(UserFolder(userId));
        var id = saved.Conversation.Info.Id;
        var path = ConversationPath(userId, id);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        string? originalPath = null;
        try
        {
            if (originalDraft is { Original: { } original })
            {
                var folder = DocumentFolder(userId, id);
                Directory.CreateDirectory(folder);
                originalPath = Path.Combine(folder, originalDraft.Document.Id.ToString("N"));
                await File.WriteAllBytesAsync(originalPath, original, ct);
            }
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, saved, Json, ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (originalPath is not null) File.Delete(originalPath);
            throw;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await _writes.WaitAsync(ct);
        try
        {
            if (Directory.Exists(UserFolder(userId))) File.Delete(ConversationPath(userId, id));
            var folder = DocumentFolder(userId, id);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        finally
        {
            _writes.Release();
        }
    }

    private static string GetTitle(string message)
    {
        var firstLine = message.Trim().Split('\n', 2)[0].TrimEnd();
        return firstLine.Length > 70 ? firstLine[..70] + "…" : firstLine;
    }

    private static async Task<StoredConversation?> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<StoredConversation>(stream, Json, ct);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private string UserFolder(Guid userId) => Path.Combine(_root, userId.ToString("N"));
    private string ConversationPath(Guid userId, Guid id) => Path.Combine(UserFolder(userId), $"{id:N}.json");
    private string DocumentFolder(Guid userId, Guid id) => Path.Combine(UserFolder(userId), $"{id:N}.files");
}

internal sealed record StoredConversation(EditorialConversation Conversation, Dictionary<Guid, StoredDraft> Drafts);
