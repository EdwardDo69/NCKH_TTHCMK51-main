namespace AuthService.Api.Storage;

public sealed record UploadedAvatar(string Url, string PublicId);

/// <summary>Lưu và xoá ảnh đại diện của tài khoản.</summary>
public interface IAvatarStorage
{
    Task<UploadedAvatar> UploadAsync(Stream content, string fileName, CancellationToken ct);

    /// <summary>Best-effort — callers should not fail the overall operation if this throws.</summary>
    Task DeleteAsync(string publicId, CancellationToken ct);
}
