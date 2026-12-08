using System.Collections.Concurrent;
using System.Threading.Channels;
using Shared.Infrastructure.Common;

namespace AiService.Api.Editorial;

internal sealed record SourceUploadStatus(Guid Id, string State, int PagesRead = 0, int ScanPages = 0,
    SourceInfo? Source = null, string? Error = null);

internal sealed class SourceUploadJobs(EditorialLibrary library, DocumentTextReader reader,
    ILogger<SourceUploadJobs> logger) : BackgroundService
{
    private const int Capacity = 3;
    private readonly SemaphoreSlim _slots = new(Capacity);
    private readonly Channel<PendingUpload> _queue = Channel.CreateBounded<PendingUpload>(Capacity);
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();

    public async Task<SourceUploadStatus> EnqueueAsync(Guid userId, IFormFile file, string title, string kind, string? url,
        CancellationToken ct)
    {
        var name = DocumentTextReader.FileName(file);
        if (!Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new EditorialInputException("Hãy chọn một tệp PDF.");
        if (!_slots.Wait(0)) throw new ConflictException("Đang có nhiều PDF chờ đọc. Hãy thử lại sau.");
        var id = Guid.NewGuid();
        try
        {
            var expiredBefore = DateTimeOffset.UtcNow.AddHours(-1);
            foreach (var job in _jobs)
                if (job.Value.CompletedAt < expiredBefore) _jobs.TryRemove(job.Key, out _);

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, ct);
            var status = new SourceUploadStatus(id, "queued");
            _jobs[id] = new Job(userId, status);
            await _queue.Writer.WriteAsync(new PendingUpload(id, userId, name, buffer.ToArray(), title, kind, url), ct);
            return status;
        }
        catch
        {
            _jobs.TryRemove(id, out _);
            _slots.Release();
            throw;
        }
    }

    public SourceUploadStatus Get(Guid userId, Guid id) =>
        _jobs.TryGetValue(id, out var job) && job.UserId == userId ? job.Status
            : throw new NotFoundException("Không tìm thấy lượt xử lý PDF. Nếu tài liệu chưa có trong kho, hãy tải tệp lên lại.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var upload in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            var status = new SourceUploadStatus(upload.Id, "reading");
            try
            {
                _jobs[upload.Id] = new Job(upload.UserId, status);
                using var content = new MemoryStream(upload.Data, writable: false);
                var file = new FormFile(content, 0, content.Length, "file", upload.Name);
                var source = await library.AddAsync(file, upload.Title, upload.Kind, upload.Url, reader, stoppingToken,
                    pdfProgress: (read, total) =>
                    {
                        status = status with { PagesRead = read, ScanPages = total };
                        _jobs[upload.Id] = new Job(upload.UserId, status);
                    });
                Finish(status with { State = "complete", Source = source });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is EditorialInputException or ConflictException)
            {
                Finish(status with { State = "failed", Error = ex.Message });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to index source PDF job {JobId}", upload.Id);
                Finish(status with { State = "failed", Error = "Chưa lưu được tệp PDF. Vui lòng thử lại." });
            }
            finally
            {
                _slots.Release();
            }

            void Finish(SourceUploadStatus result) => _jobs[upload.Id] = new Job(upload.UserId, result, DateTimeOffset.UtcNow);
        }
    }

    private sealed record Job(Guid UserId, SourceUploadStatus Status, DateTimeOffset? CompletedAt = null);
    private sealed record PendingUpload(Guid Id, Guid UserId, string Name, byte[] Data, string Title, string Kind, string? Url);
}
