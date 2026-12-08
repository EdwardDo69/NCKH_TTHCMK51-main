using System.Text;
using ContentService.Api.Storage;
using Microsoft.Extensions.Options;

namespace ContentService.Tests.Storage;

public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tthcm-storage-{Guid.NewGuid():N}");

    private LocalFileStorage CreateStorage() => new(Options.Create(new LocalFileStorageOptions
    {
        RootPath = _root,
        PublicBaseUrl = "http://localhost:8080/",
    }));

    [Fact]
    public async Task UploadPersistsAcrossInstancesAndDeleteRemovesFile()
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\nexample");
        await using var input = new MemoryStream(bytes);
        var uploaded = await CreateStorage().UploadAsync(input, "../../lecture.pdf", default);

        var restartedStorage = CreateStorage();
        var path = restartedStorage.GetFilePath(uploaded.PublicId)!;
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.Equal((long)bytes.Length, uploaded.FileSize);
        Assert.Equal($"http://localhost:8080/api/v1/content/files/{uploaded.PublicId}", uploaded.Url);

        await restartedStorage.DeleteAsync(uploaded.PublicId, default);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("../secret.pdf")]
    [InlineData("/etc/passwd")]
    [InlineData("tthcm/materials/legacy-id")]
    [InlineData("lecture.pdf")]
    public async Task NonLocalIdentifiersCannotResolveOrDeleteFiles(string identifier)
    {
        var storage = CreateStorage();
        Assert.Null(storage.GetFilePath(identifier));
        await storage.DeleteAsync(identifier, default);
    }

    [Fact]
    public async Task CancelledUploadLeavesNoPartialFile()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var input = new MemoryStream(new byte[64]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateStorage().UploadAsync(input, "lecture.pdf", cancellation.Token));
        Assert.Empty(Directory.GetFiles(_root));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
