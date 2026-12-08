using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Shared.Infrastructure.Common;

namespace AiService.Api.Editorial;

internal sealed class DraftDocuments(IDistributedCache cache)
{
    public async Task<DraftDocument> StoreAsync(Guid userId, string fileName, string text, CancellationToken ct, byte[]? original = null)
    {
        var document = new DraftDocument(Guid.NewGuid(), fileName, original is not null);
        var draft = new StoredDraft(document, text, original);
        await cache.SetAsync(Key(userId, document.Id), JsonSerializer.SerializeToUtf8Bytes(draft),
            new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(1) }, ct);
        return document;
    }

    public async Task<StoredDraft> GetAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var data = await cache.GetAsync(Key(userId, id), ct);
        if (data is null)
            throw new NotFoundException("Bài viết đã hết phiên hoặc không có trong cuộc trò chuyện. Hãy đính kèm lại tệp.");
        return JsonSerializer.Deserialize<StoredDraft>(data)
            ?? throw new NotFoundException("Chưa đọc được bài viết đã đính kèm. Hãy đính kèm lại tệp.");
    }

    private static string Key(Guid userId, Guid id) => $"editorial:draft:{userId:N}:{id:N}";
}

internal sealed record StoredDraft(DraftDocument Document, string Text, byte[]? Original = null);
