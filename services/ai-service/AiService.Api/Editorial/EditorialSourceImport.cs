namespace AiService.Api.Editorial;

internal sealed class EditorialSourceImport(
    IConfiguration config, IServiceProvider services, DocumentTextReader reader, ILogger<EditorialSourceImport> logger) : IHostedService
{
    private const int ImportedTextLimit = 2_000_000;

    public async Task StartAsync(CancellationToken ct)
    {
        var root = config["Editorial:ImportPath"];
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return;

        var library = services.GetRequiredService<EditorialLibrary>();
        var officialNames = (config.GetSection("Editorial:OfficialFiles").Get<string[]>() ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        });
        var imported = 0;
        var skipped = 0;
        var excluded = 0;
        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetExtension(path).ToLowerInvariant() is not (".doc" or ".docx" or ".pdf"))
                continue;

            var name = Path.GetFileName(path);
            try
            {
                await using var stream = File.OpenRead(path);
                var file = new FormFile(stream, 0, stream.Length, "file", name);
                var kind = officialNames.Contains(name) ? "official" : "reference";
                if (await library.ImportAsync(file, kind, reader, ct, ImportedTextLimit) is null) excluded++;
                else imported++;
            }
            catch (Exception ex) when (ex is EditorialInputException or Shared.Infrastructure.Common.ConflictException or
                IOException or UnauthorizedAccessException)
            {
                skipped++;
                logger.LogWarning("Không nhập được tài liệu nguồn {FileName}. {Reason}", name, ex.Message);
            }
        }

        logger.LogInformation("Kho tài liệu nguồn có {Imported} tệp đã lập chỉ mục từ thư mục nhập, bỏ qua {Skipped} tệp lỗi và {Excluded} tệp đã xoá khỏi kho.",
            imported, skipped, excluded);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
