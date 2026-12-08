using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shared.Infrastructure.Common;

namespace AiService.Api.Editorial;

public sealed class EditorialLibrary
{
    private const int MaxSources = 100;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root;
    private readonly string _trash;
    private readonly SemaphoreSlim _updates = new(1);
    private volatile LibrarySnapshot _snapshot;

    public EditorialLibrary(IConfiguration configuration, IWebHostEnvironment environment)
    {
        _root = configuration["Editorial:StoragePath"] ??
            Path.Combine(environment.ContentRootPath, "uploads", "materials", ".editorial");
        _trash = Path.GetFullPath(Path.Combine(_root, "..", "Thùng rác"));
        Directory.CreateDirectory(_root);
        var sources = Directory.EnumerateDirectories(_root)
            .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _))
            .Select(Load).ToArray();
        var settings = Path.Combine(_root, "thresholds.json");
        var thresholds = File.Exists(settings)
            ? Deserialize<ReviewThresholds>(settings)
            : new ReviewThresholds(30, 20);
        _snapshot = new LibrarySnapshot(sources, thresholds);
    }

    internal LibrarySnapshot Snapshot => _snapshot;

    public SourceLibrary GetLibrary()
    {
        var snapshot = _snapshot;
        return new SourceLibrary(snapshot.Sources.Select(item => item.Info).OrderByDescending(info => info.IndexedAt).ToArray(),
            snapshot.Thresholds);
    }

    public async Task<SourceInfo> AddAsync(IFormFile file, string title, string kind, string? url,
        DocumentTextReader reader, CancellationToken ct, int textLimit = DocumentTextReader.SourceLimit,
        Action<int, int>? pdfProgress = null) =>
        (await AddCoreAsync(file, title, kind, url, reader, ct, textLimit, pdfProgress, importing: false))!;

    internal Task<SourceInfo?> ImportAsync(IFormFile file, string kind, DocumentTextReader reader, CancellationToken ct,
        int textLimit) => AddCoreAsync(file, "", kind, null, reader, ct, textLimit, null, importing: true);

    private async Task<SourceInfo?> AddCoreAsync(IFormFile file, string title, string kind, string? url,
        DocumentTextReader reader, CancellationToken ct, int textLimit, Action<int, int>? pdfProgress, bool importing)
    {
        var name = DocumentTextReader.FileName(file);
        var requestedTitle = title.Trim();
        var uploadTitle = requestedTitle.Length == 0 ? Path.GetFileNameWithoutExtension(name) : requestedTitle;
        if (requestedTitle.Length > 240 || requestedTitle.Any(char.IsControl))
            throw new EditorialInputException("Tên tài liệu nguồn phải nằm trên một dòng và tối đa 240 ký tự.");
        if (kind is not ("official" or "reference"))
            throw new EditorialInputException("Hãy chọn loại tài liệu nguồn.");
        url = ValidateUrl(url);

        string hash;
        using (var stream = file.OpenReadStream())
            hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        if (importing && File.Exists(ImportExclusion(hash, name))) return null;
        if (FindExisting(_snapshot, hash, uploadTitle, kind, url) is { } duplicate)
            return duplicate.Info;

        var content = pdfProgress is null ? await reader.ReadAsync(file, textLimit, ct)
            : await reader.ReadSourcePdfAsync(file, pdfProgress, ct);
        var body = new EditorialText(content);
        if (body.Tokens.Length == 0)
            throw new EditorialInputException("Tệp nguồn không có từ ngữ có thể lập chỉ mục.");
        title = requestedTitle.Length == 0 ? EditorialSourceTitle.FromContent(body, uploadTitle) : requestedTitle;
        var info = new SourceInfo(Guid.NewGuid(), title, name, kind, url, file.Length, DateTimeOffset.UtcNow);
        var stored = new StoredSource(info, hash, title == uploadTitle ? null : uploadTitle);
        var indexed = new IndexedSource(stored, body);

        await _updates.WaitAsync(ct);
        try
        {
            var snapshot = _snapshot;
            if (importing && File.Exists(ImportExclusion(hash, name))) return null;
            if (FindExisting(snapshot, hash, uploadTitle, kind, url) is { } existing)
                return existing.Info;
            if (snapshot.Sources.Length >= MaxSources)
                throw new ConflictException($"Kho tài liệu đã đạt giới hạn {MaxSources} tệp.");

            var temporary = Path.Combine(_root, $".pending-{info.Id:N}");
            Directory.CreateDirectory(temporary);
            try
            {
                await using (var original = File.Create(Path.Combine(temporary, name)))
                    await file.CopyToAsync(original, ct);
                await File.WriteAllTextAsync(Path.Combine(temporary, "text.txt"), content, ct);
                await File.WriteAllTextAsync(Path.Combine(temporary, "source.json"), JsonSerializer.Serialize(stored, Json), ct);
                ct.ThrowIfCancellationRequested();
                Directory.Move(temporary, SourceFolder(info.Id));
                _snapshot = snapshot with { Sources = [.. snapshot.Sources, indexed] };
            }
            finally
            {
                if (Directory.Exists(temporary))
                    Directory.Delete(temporary, recursive: true);
            }
            return info;
        }
        finally
        {
            _updates.Release();
        }
    }

    public async Task<ReviewThresholds> SaveThresholdsAsync(ReviewThresholds thresholds, CancellationToken ct)
    {
        if (thresholds.CitedPercent is < 0 or > 100 || thresholds.UncreditedPercent is < 0 or > 100)
            throw new EditorialInputException("Mỗi ngưỡng phải nằm trong khoảng 0–100%.");

        await _updates.WaitAsync(ct);
        try
        {
            var temporary = Path.Combine(_root, $"thresholds-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(thresholds, Json), ct);
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, Path.Combine(_root, "thresholds.json"), overwrite: true);
                _snapshot = _snapshot with { Thresholds = thresholds };
                return thresholds;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            _updates.Release();
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        await _updates.WaitAsync(ct);
        try
        {
            var snapshot = _snapshot;
            var source = FindSource(snapshot, id);
            var exclusion = ImportExclusion(source.Stored.Hash, source.Info.FileName);
            var alreadyExcluded = File.Exists(exclusion);
            Directory.CreateDirectory(_trash);
            var trashed = Path.Combine(_trash, id.ToString("N"));
            if (!alreadyExcluded) File.WriteAllText(exclusion, "");
            try
            {
                Directory.Move(SourceFolder(id), trashed);
            }
            catch
            {
                if (!alreadyExcluded) File.Delete(exclusion);
                throw;
            }
            _snapshot = snapshot with { Sources = snapshot.Sources.Where(item => item.Info.Id != id).ToArray() };
        }
        finally
        {
            _updates.Release();
        }
    }

    public (SourceInfo Info, Stream Content) GetOriginal(Guid id)
    {
        var source = FindSource(_snapshot, id);
        var folder = SourceFolder(id);
        var original = Path.Combine(folder, Path.GetFileName(source.Info.FileName));
        try
        {
            var path = File.Exists(original) ? original : Path.Combine(folder, "original");
            return (source.Info, new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NotFoundException("Không tìm thấy tệp nguồn.");
        }
    }

    public async Task<SourceDocument> ReadSourceAsync(Guid id, CancellationToken ct)
    {
        var source = await UpdateSourceAsync(id, stored => stored with
        {
            Info = stored.Info with { ViewCount = stored.Info.ViewCount + 1 },
        }, ct);
        return new SourceDocument(source.Info.Title, source.Body.Value, source.Info.ViewCount);
    }

    public async Task<SourceInfo> RenameAsync(Guid id, string? title, CancellationToken ct)
    {
        title = title?.Trim();
        if (string.IsNullOrWhiteSpace(title) || title.Length > 240 || title.Any(char.IsControl))
            throw new EditorialInputException("Nhập tên tài liệu trên một dòng, tối đa 240 ký tự.");

        var source = await UpdateSourceAsync(id, stored => stored.Info.Title == title ? stored : stored with
        {
            Info = stored.Info with { Title = title },
            OriginalTitle = stored.OriginalTitle ?? stored.Info.Title,
        }, ct);
        return source.Info;
    }

    private async Task<IndexedSource> UpdateSourceAsync(Guid id, Func<StoredSource, StoredSource> update, CancellationToken ct)
    {
        await _updates.WaitAsync(ct);
        try
        {
            var snapshot = _snapshot;
            var source = FindSource(snapshot, id);
            var stored = update(source.Stored);
            if (stored == source.Stored) return source;
            var updated = source.WithMetadata(stored);
            var folder = SourceFolder(id);
            var temporary = Path.Combine(folder, $".source-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(stored, Json), ct);
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, Path.Combine(folder, "source.json"), overwrite: true);
                _snapshot = snapshot with { Sources = snapshot.Sources.Select(item => item.Info.Id == id ? updated : item).ToArray() };
                return updated;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            _updates.Release();
        }
    }

    private string SourceFolder(Guid id) => Path.Combine(_root, id.ToString("N"));

    private string ImportExclusion(string hash, string fileName) => Path.Combine(_root,
        $".excluded-{hash}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fileName)))}");

    private static IndexedSource FindSource(LibrarySnapshot snapshot, Guid id) =>
        snapshot.Sources.FirstOrDefault(item => item.Info.Id == id)
        ?? throw new NotFoundException("Không tìm thấy tài liệu nguồn.");

    private static IndexedSource? FindExisting(LibrarySnapshot snapshot, string hash, string title, string kind, string? url) =>
        snapshot.Sources.FirstOrDefault(item => item.Stored.Hash == hash &&
            (item.Info.Title == title || item.Stored.OriginalTitle == title) &&
            item.Info.Kind == kind && item.Info.Url == url);

    private static IndexedSource Load(string folder) =>
        new(Deserialize<StoredSource>(Path.Combine(folder, "source.json")),
            new EditorialText(File.ReadAllText(Path.Combine(folder, "text.txt"))));

    private static T Deserialize<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"Invalid data: {path}");

    private static string? ValidateUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var url = value.Trim();
        if (url.Length > 2_000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
            throw new EditorialInputException("Đường dẫn nguồn phải là địa chỉ HTTP hoặc HTTPS hợp lệ.");
        return uri.AbsoluteUri;
    }
}

internal sealed record StoredSource(SourceInfo Info, string Hash, string? OriginalTitle = null);

internal sealed record IndexedSource(StoredSource Stored, EditorialText Body)
{
    public SourceInfo Info => Stored.Info;
    public HashSet<string> TitleTerms { get; private init; } = GetTitleTerms(Stored.Info.Title);
    public ulong[] Fingerprints { get; } = OverlapChecker.Fingerprints(Body.Tokens);
    public IndexedPassage[] Passages { get; } = MakePassages(Body);

    public IndexedSource WithMetadata(StoredSource stored) => this with
    {
        Stored = stored,
        TitleTerms = stored.Info.Title == Info.Title ? TitleTerms : GetTitleTerms(stored.Info.Title),
    };

    private static HashSet<string> GetTitleTerms(string title) => new EditorialText(title).Tokens
        .Select(word => word.Key).ToHashSet(StringComparer.Ordinal);

    private static IndexedPassage[] MakePassages(EditorialText body)
    {
        const int size = 100;
        const int stride = 80;
        var passages = new List<IndexedPassage>();
        for (var start = 0; start < body.Tokens.Length; start += stride)
        {
            var end = Math.Min(start + size, body.Tokens.Length);
            var firstOffset = body.Tokens[start].Start;
            var lastOffset = body.Tokens[end - 1].End;
            var terms = body.Tokens[start..end].Select(token => token.Key).ToHashSet(StringComparer.Ordinal);
            var value = body.Slice(firstOffset, lastOffset);
            if (value.Length <= 2_500)
                passages.Add(new IndexedPassage(body.LineAt(firstOffset), body.LineAt(lastOffset - 1), value, terms));
            if (end == body.Tokens.Length)
                break;
        }
        return passages.ToArray();
    }
}

internal sealed record IndexedPassage(int FirstLine, int LastLine, string Text, HashSet<string> Terms);

internal sealed record LibrarySnapshot(IndexedSource[] Sources, ReviewThresholds Thresholds)
{
    public SourcePassage[] Retrieve(EditorialText query, bool officialOnly, int max)
    {
        var passages = Sources
            .Where(source => !officialOnly || source.Info.Kind == "official")
            .SelectMany(source => source.Passages.Select(passage => (source.Info, source.TitleTerms, Passage: passage)))
            .ToArray();
        if (passages.Length == 0)
            return [];

        const int sectionSize = 500;
        var sectionCount = Math.Clamp((query.Tokens.Length + sectionSize - 1) / sectionSize, 1, 6);
        var selected = new HashSet<IndexedPassage>();
        var results = new List<SourcePassage>();
        for (var section = 0; section < sectionCount; section++)
        {
            var from = query.Tokens.Length * section / sectionCount;
            var to = query.Tokens.Length * (section + 1) / sectionCount;
            var queryTerms = query.Tokens[from..to].Where(token => token.Key.Length > 1)
                .GroupBy(token => token.Key).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            if (queryTerms.Count == 0)
                continue;
            var documentCounts = queryTerms.Keys.ToDictionary(term => term, _ => 0, StringComparer.Ordinal);
            foreach (var (_, _, passage) in passages)
                foreach (var term in passage.Terms)
                    if (documentCounts.TryGetValue(term, out var count))
                        documentCounts[term] = count + 1;
            var weights = queryTerms.ToDictionary(pair => pair.Key,
                pair => Math.Log(1 + pair.Value) * Math.Log(1 + (passages.Length + 0.5) / (documentCounts[pair.Key] + 0.5)),
                StringComparer.Ordinal);

            var scores = passages.Select(item =>
            {
                var bodyHits = item.Passage.Terms.Where(weights.ContainsKey).ToArray();
                var titleHits = item.TitleTerms.Where(weights.ContainsKey).ToArray();
                var hits = bodyHits.Union(titleHits).Take(2).Count();
                var bodyScore = bodyHits.Sum(term => weights[term]) / Math.Sqrt(item.Passage.Terms.Count);
                var titleScore = titleHits.Sum(term => weights[term]) / Math.Sqrt(Math.Max(1, item.TitleTerms.Count));
                var score = hits < Math.Min(2, weights.Count) ? 0 : bodyScore + 0.75 * titleScore;
                return (item.Info, item.Passage, Score: score);
            });
            foreach (var (info, passage, _) in scores.Where(item => item.Score > 0)
                .OrderByDescending(item => item.Score).Take(max / sectionCount))
            {
                if (selected.Add(passage))
                    results.Add(new SourcePassage(results.Count + 1, info, passage.FirstLine, passage.LastLine, passage.Text));
            }
        }
        return results.ToArray();
    }
}
