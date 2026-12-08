namespace AuthService.Api.Community;

internal static class CommunityUploads
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private static readonly IReadOnlyDictionary<string, string> FileTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public static async Task<List<CommunityAttachment>> ReadAsync(IFormFileCollection files, Guid postId,
        Guid? commentId, CancellationToken ct)
    {
        if (files.Count > 3 || files.Sum(file => file.Length) > MaxBytes)
            throw CommunityService.Invalid("files", "Có thể đính kèm tối đa 3 tệp với tổng dung lượng 5 MB.");

        var attachments = new List<CommunityAttachment>(files.Count);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
            if (name.Length is 0 or > 255 || name.Any(char.IsControl) || file.Length == 0 ||
                !FileTypes.TryGetValue(Path.GetExtension(name), out var contentType))
            {
                throw CommunityService.Invalid("files", "Hãy chọn tệp DOC, DOCX, PDF, TXT, JPG, PNG, WebP hoặc GIF có nội dung và tên hợp lệ.");
            }

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, ct);
            attachments.Add(new CommunityAttachment
            {
                PostId = postId, CommentId = commentId, FileName = name, ContentType = contentType, Content = buffer.ToArray(),
            });
        }
        return attachments;
    }
}
