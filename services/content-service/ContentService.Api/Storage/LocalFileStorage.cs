using Microsoft.Extensions.Options;

namespace ContentService.Api.Storage;

public sealed class LocalFileStorageOptions
{
    public string RootPath { get; set; } = "uploads/materials";
    public string PublicBaseUrl { get; set; } = "http://localhost:8080";
}

/// <summary>Stores PDFs outside the build output in a persistent, mounted directory.</summary>
public sealed class LocalFileStorage(IOptions<LocalFileStorageOptions> options) : IFileStorage
{
    private readonly string _rootPath = Path.GetFullPath(options.Value.RootPath);
    private readonly string _publicBaseUrl = options.Value.PublicBaseUrl.TrimEnd('/');

    public async Task<UploadedFile> UploadAsync(Stream content, string fileName, CancellationToken ct)
    {
        Directory.CreateDirectory(_rootPath);
        // Never use the browser-supplied filename as a filesystem path.
        var storageName = $"{Guid.NewGuid():N}.pdf";
        var path = Path.Combine(_rootPath, storageName);
        long size;
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(target, ct);
            size = target.Length;
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        return new UploadedFile($"{_publicBaseUrl}/api/v1/content/files/{storageName}", storageName, size);
    }

    public string? GetFilePath(string storageName)
    {
        // Only generated identifiers are accepted, including for deletion. Legacy Cloudinary
        // IDs and traversal paths cannot reference files outside the upload directory.
        if (!storageName.EndsWith(".pdf", StringComparison.Ordinal)
            || !Guid.TryParseExact(storageName[..^4], "N", out _))
            return null;

        return Path.Combine(_rootPath, storageName);
    }

    public Task DeleteAsync(string publicId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = GetFilePath(publicId);
        if (path is not null)
            File.Delete(path);
        return Task.CompletedTask;
    }
}
