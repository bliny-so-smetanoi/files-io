using Amazon.CloudFront;
using Amazon.S3;
using Amazon.S3.Model;
using FilesIo.Application.Abstractions;
using FilesIo.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace FilesIo.Infrastructure.Downloads;

/// <summary>CloudFront canned-policy signed URLs for the download distribution (trusted key group).</summary>
internal sealed class CloudFrontDownloadUrlSigner : IDownloadUrlSigner
{
    private readonly DownloadOptions _options;

    public CloudFrontDownloadUrlSigner(IOptions<DownloadOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public Task<Uri> CreateDownloadUrlAsync(string objectKey, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var resource = new UriBuilder(Uri.UriSchemeHttps, _options.CloudFrontDomain!) { Path = objectKey }.Uri.AbsoluteUri;
        using var key = new StringReader(_options.CloudFrontPrivateKeyPem!);
        try
        {
            var signed = AmazonCloudFrontUrlSigner.GetCannedSignedURL(resource, key, _options.CloudFrontKeyPairId!, expiresAt.UtcDateTime);
            return Task.FromResult(new Uri(signed));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "Download URL signing failed.", ex);
        }
    }
}

/// <summary>S3 presigned GET. Local development only; never enabled in AWS environments.</summary>
internal sealed class S3PresignedDownloadUrlSigner : IDownloadUrlSigner
{
    private readonly IAmazonS3 _presigner;
    private readonly StorageOptions _options;

    public S3PresignedDownloadUrlSigner(S3Clients clients, IOptions<StorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(options);
        _presigner = clients.Presigner;
        _options = options.Value;
    }

    public async Task<Uri> CreateDownloadUrlAsync(string objectKey, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var endpoint = _options.PublicServiceUrl ?? _options.ServiceUrl;
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = expiresAt.UtcDateTime,
            Protocol = endpoint?.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS,
        };

        try
        {
            return new Uri(await _presigner.GetPreSignedURLAsync(request).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is AmazonS3Exception or Amazon.Runtime.AmazonClientException)
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "Download URL signing failed.", ex);
        }
    }
}
