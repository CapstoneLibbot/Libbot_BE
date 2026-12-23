using Amazon.S3;
using Amazon.S3.Model;
using LiBot.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace LiBot.Infrastructure.Services;

/// <summary>Cloudflare R2 (and S3-protocol compatible) implementation of <see cref="IObjectStorageService"/>.</summary>
public sealed class CloudflareR2ObjectStorageService : IPatrolEvidenceStorage, IDisposable
{
    private readonly string _bucketName;
    private readonly AmazonS3Client? _client;

    public bool IsConfigured => _client is not null;

    public CloudflareR2ObjectStorageService(IConfiguration configuration)
    {
        var section = configuration.GetSection("ObjectStorage");
        if (!section.Exists())
            section = configuration.GetSection("PatrolEvidenceStorage");

        var provider = section["Provider"]?.Trim().ToUpperInvariant() ?? "R2";
        var accountId = section["AccountId"]?.Trim();
        var accessKeyId = section["AccessKeyId"]?.Trim();
        var secretAccessKey = section["SecretAccessKey"]?.Trim();
        _bucketName = section["BucketName"]?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(accessKeyId)
            || string.IsNullOrWhiteSpace(secretAccessKey) || string.IsNullOrWhiteSpace(_bucketName))
            return;

        var endpoint = section["Endpoint"]?.Trim();
        var region = section["Region"]?.Trim();
        if (provider is not ("R2" or "S3"))
            throw new InvalidOperationException("ObjectStorage:Provider must be R2 or S3.");
        if (provider == "R2")
        {
            region = string.IsNullOrWhiteSpace(region) ? "auto" : region;
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                if (string.IsNullOrWhiteSpace(accountId))
                    throw new InvalidOperationException("ObjectStorage:AccountId is required when the R2 endpoint is not specified.");
                endpoint = $"https://{accountId}.r2.cloudflarestorage.com";
            }
        }
        else
        {
            region = string.IsNullOrWhiteSpace(region) ? "us-east-1" : region;
            if (string.IsNullOrWhiteSpace(endpoint))
                endpoint = $"https://s3.{region}.amazonaws.com";
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)
            || endpointUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("ObjectStorage:Endpoint must be a valid HTTPS URL.");

        var s3Config = new AmazonS3Config
        {
            ServiceURL = endpointUri.ToString().TrimEnd('/'),
            ForcePathStyle = true,
            AuthenticationRegion = region,
            UseHttp = false,
        };
        _client = new AmazonS3Client(accessKeyId, secretAccessKey, s3Config);
    }

    public string CreateUploadUrl(string objectKey, string contentType, TimeSpan lifetime)
    {
        var client = RequireClient();
        return client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucketName,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = DateTime.UtcNow.Add(lifetime),
        });
    }

    public string CreateDownloadUrl(string objectKey, TimeSpan lifetime)
    {
        var client = RequireClient();
        return client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucketName,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime),
        });
    }

    public async Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken) =>
        await GetObjectSizeAsync(objectKey, cancellationToken) is not null;

    public async Task<long?> GetObjectSizeAsync(string objectKey, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        try
        {
            var metadata = await client.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = _bucketName,
                Key = objectKey,
            }, cancellationToken);
            return metadata.ContentLength;
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task UploadAsync(string objectKey, string contentType, byte[] bytes, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        await using var stream = new MemoryStream(bytes, writable: false);
        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucketName,
            Key = objectKey,
            InputStream = stream,
            ContentType = contentType,
            AutoCloseStream = false,
            DisablePayloadSigning = true,
            DisableDefaultChecksumValidation = true,
        }, cancellationToken);
    }

    private AmazonS3Client RequireClient() => _client
        ?? throw new InvalidOperationException("Object storage is not configured.");

    public void Dispose() => _client?.Dispose();
}
