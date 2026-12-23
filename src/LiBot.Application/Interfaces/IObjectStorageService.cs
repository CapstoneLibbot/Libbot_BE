namespace LiBot.Application.Interfaces;

/// <summary>Provider-agnostic abstraction for object storage (e.g., Cloudflare R2).</summary>
public interface IObjectStorageService
{
    bool IsConfigured { get; }
    string CreateUploadUrl(string objectKey, string contentType, TimeSpan lifetime);
    string CreateDownloadUrl(string objectKey, TimeSpan lifetime);
    Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken);
    Task<long?> GetObjectSizeAsync(string objectKey, CancellationToken cancellationToken);
    Task UploadAsync(string objectKey, string contentType, byte[] bytes, CancellationToken cancellationToken);
}
