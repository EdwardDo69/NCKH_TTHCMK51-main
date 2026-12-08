using Microsoft.Extensions.Options;

namespace AuthService.Api.Storage;

internal sealed class AvatarStorage(LocalAvatarStorage local, CloudinaryAvatarStorage cloud, IOptions<CloudinaryOptions> options)
    : IAvatarStorage
{
    private bool CloudConfigured => !string.IsNullOrWhiteSpace(options.Value.CloudName) &&
        !string.IsNullOrWhiteSpace(options.Value.ApiKey) && !string.IsNullOrWhiteSpace(options.Value.ApiSecret);

    public Task<UploadedAvatar> UploadAsync(Stream content, string fileName, CancellationToken ct) =>
        CloudConfigured ? cloud.UploadAsync(content, fileName, ct) : local.UploadAsync(content, fileName, ct);

    public Task DeleteAsync(string publicId, CancellationToken ct) => LocalAvatarStorage.Owns(publicId)
        ? local.DeleteAsync(publicId, ct)
        : CloudConfigured ? cloud.DeleteAsync(publicId, ct) : Task.CompletedTask;
}
