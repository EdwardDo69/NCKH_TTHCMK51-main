using FluentValidation;
using FluentValidation.Results;

namespace AuthService.Api.Storage;

internal sealed class LocalAvatarStorage(IConfiguration configuration, IWebHostEnvironment environment) : IAvatarStorage
{
    private const string Prefix = "local:";
    private readonly string _root = configuration["AvatarStorage:RootPath"] ??
        Path.Combine(environment.ContentRootPath, "uploads", "avatars");

    public async Task<UploadedAvatar> UploadAsync(Stream content, string fileName, CancellationToken ct)
    {
        var header = new byte[12];
        var count = await content.ReadAtLeastAsync(header, header.Length, false, ct);
        var extension = DetectExtension(header.AsSpan(0, count)) ?? throw new ValidationException(
            [new ValidationFailure("file", "Tệp không phải ảnh JPG, PNG hoặc WebP hợp lệ.")]);
        Directory.CreateDirectory(_root);
        var name = $"{Guid.NewGuid():N}{extension}";
        var path = Path.Combine(_root, name);
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await stream.WriteAsync(header.AsMemory(0, count), ct);
                await content.CopyToAsync(stream, ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path);
            return new UploadedAvatar($"/api/v1/auth/avatars/{name}", Prefix + name);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task DeleteAsync(string publicId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Owns(publicId) && MimeType(publicId[Prefix.Length..]) is not null)
            File.Delete(Path.Combine(_root, publicId[Prefix.Length..]));
        return Task.CompletedTask;
    }

    public (Stream Stream, string ContentType)? Open(string name)
    {
        var contentType = MimeType(name);
        if (contentType is null) return null;
        try
        {
            var stream = new FileStream(Path.Combine(_root, name), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return (stream, contentType);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static bool Owns(string publicId) => publicId.StartsWith(Prefix, StringComparison.Ordinal);

    private static string? MimeType(string name)
    {
        if (name.Length < 36 || !Guid.TryParseExact(name[..32], "N", out _)) return null;
        return name[32..] switch { ".jpg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp", _ => null };
    }

    private static string? DetectExtension(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })) return ".png";
        if (header.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return ".jpg";
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8)) return ".webp";
        return null;
    }
}
