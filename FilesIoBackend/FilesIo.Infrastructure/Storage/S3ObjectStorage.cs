using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using FilesIo.Application.Abstractions;
using FilesIo.Application.Uploads;
using Microsoft.Extensions.Options;

namespace FilesIo.Infrastructure.Storage;

/// <summary>S3 implementation of <see cref="IObjectStorage"/>. Uses the default AWS credential chain (instance profile on EC2).</summary>
internal sealed class S3ObjectStorage : IObjectStorage
{
    internal const string MetaFileName = "filename";
    internal const string MetaContentType = "declared-content-type";
    internal const string MetaSize = "declared-size";
    internal const string MetaExpiresAt = "expires-at";

    private readonly IAmazonS3 _s3;
    private readonly IAmazonS3 _presigner;
    private readonly StorageOptions _options;

    public S3ObjectStorage(S3Clients clients, IOptions<StorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(options);
        _s3 = clients.Api;
        _presigner = clients.Presigner;
        _options = options.Value;
    }

    public async Task<string> CreateMultipartUploadAsync(string objectKey, StoredObjectMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var request = new InitiateMultipartUploadRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            // Served as opaque bytes; the declared type is kept as metadata only, so browsers never render uploads inline.
            ContentType = FileNameRules.DefaultContentType,
        };
        request.Headers.ContentDisposition = FileNameRules.AttachmentContentDisposition(metadata.FileName);
        request.Metadata.Add(MetaFileName, Uri.EscapeDataString(metadata.FileName));
        request.Metadata.Add(MetaContentType, metadata.ContentType);
        request.Metadata.Add(MetaSize, metadata.Size.ToString(CultureInfo.InvariantCulture));
        request.Metadata.Add(MetaExpiresAt, metadata.ExpiresAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        var response = await CallAsync(() => _s3.InitiateMultipartUploadAsync(request, cancellationToken)).ConfigureAwait(false);
        return response.UploadId;
    }

    public async Task<Uri> CreateUploadPartUrlAsync(string objectKey, string providerUploadId, int partNumber, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            UploadId = providerUploadId,
            PartNumber = partNumber,
            Expires = expiresAt.UtcDateTime,
            Protocol = PresignProtocol,
        };

        var url = await CallAsync(() => _presigner.GetPreSignedURLAsync(request)).ConfigureAwait(false);
        return new Uri(url);
    }

    public async Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken)
    {
        var parts = new List<UploadedPart>();
        string? marker = null;
        while (true)
        {
            var request = new ListPartsRequest
            {
                BucketName = _options.BucketName,
                Key = objectKey,
                UploadId = providerUploadId,
                MaxParts = 1000,
                PartNumberMarker = marker,
            };

            var response = await CallAsync(() => _s3.ListPartsAsync(request, cancellationToken)).ConfigureAwait(false);
            foreach (var part in response.Parts ?? [])
            {
                parts.Add(new UploadedPart(part.PartNumber ?? 0, part.ETag ?? string.Empty, part.Size ?? -1));
            }

            if (response.IsTruncated != true)
            {
                return parts;
            }

            var next = response.NextPartNumberMarker?.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(next) || string.Equals(next, marker, StringComparison.Ordinal))
            {
                throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "ListParts pagination did not advance.");
            }

            marker = next;
        }
    }

    public async Task CompleteMultipartUploadAsync(string objectKey, string providerUploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var request = new CompleteMultipartUploadRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            UploadId = providerUploadId,
            PartETags = parts.Select(p => new PartETag(p.PartNumber, p.ETag)).ToList(),
        };

        await CallAsync(() => _s3.CompleteMultipartUploadAsync(request, cancellationToken)).ConfigureAwait(false);
    }

    public Task AbortMultipartUploadAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken) =>
        CallAsync(() => _s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
            UploadId = providerUploadId,
        }, cancellationToken));

    public async Task<StoredObject?> HeadObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        GetObjectMetadataResponse response;
        try
        {
            response = await CallAsync(() => _s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = _options.BucketName,
                Key = objectKey,
            }, cancellationToken)).ConfigureAwait(false);
        }
        catch (ObjectStorageException ex) when (ex.Kind == ObjectStorageErrorKind.NotFound)
        {
            return null;
        }

        return new StoredObject(response.ContentLength, ParseMetadata(response.Metadata));
    }

    public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken) =>
        CallAsync(() => _s3.DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = _options.BucketName,
            Key = objectKey,
        }, cancellationToken));

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CallAsync(() => _s3.HeadBucketAsync(new HeadBucketRequest { BucketName = _options.BucketName }, cancellationToken)).ConfigureAwait(false);
            return true;
        }
        catch (ObjectStorageException)
        {
            return false;
        }
    }

    internal static StoredObjectMetadata? ParseMetadata(MetadataCollection metadata)
    {
        var fileName = Get(metadata, MetaFileName);
        var contentType = Get(metadata, MetaContentType);
        var size = Get(metadata, MetaSize);
        var expiresAt = Get(metadata, MetaExpiresAt);
        if (fileName is null || contentType is null || size is null || expiresAt is null)
        {
            return null;
        }

        if (!long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSize)
            || !DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedExpiry))
        {
            return null;
        }

        string decodedName;
        try
        {
            decodedName = Uri.UnescapeDataString(fileName);
        }
        catch (UriFormatException)
        {
            return null;
        }

        return new StoredObjectMetadata(decodedName, contentType, parsedSize, parsedExpiry);
    }

    private static string? Get(MetadataCollection metadata, string name)
    {
        var value = metadata[name];
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private Protocol PresignProtocol =>
        (_options.PublicServiceUrl ?? _options.ServiceUrl)?.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS;

    private static async Task CallAsync(Func<Task> call) =>
        await CallAsync(async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    /// <summary>Translates AWS SDK failures into storage errors; cancellation propagates unchanged.</summary>
    private static async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound
            || string.Equals(ex.ErrorCode, "NoSuchUpload", StringComparison.Ordinal)
            || string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.Ordinal))
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.NotFound, "Object or upload not found.", ex);
        }
        catch (Exception ex) when (ex is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "Storage request failed.", ex);
        }
    }
}
