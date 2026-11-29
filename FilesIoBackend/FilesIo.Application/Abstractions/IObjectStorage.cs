namespace FilesIo.Application.Abstractions;

/// <summary>
/// Storage port for multipart objects. Implemented in Infrastructure (S3); the application never sees AWS SDK types.
/// Implementations throw <see cref="ObjectStorageException"/> for provider failures.
/// </summary>
public interface IObjectStorage
{
    /// <summary>Starts a multipart upload and returns the provider's upload identifier.</summary>
    Task<string> CreateMultipartUploadAsync(string objectKey, StoredObjectMetadata metadata, CancellationToken cancellationToken);

    /// <summary>Creates a short-lived URL the browser can PUT one part to.</summary>
    Task<Uri> CreateUploadPartUrlAsync(string objectKey, string providerUploadId, int partNumber, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>Lists every uploaded part (all pages).</summary>
    Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken);

    Task CompleteMultipartUploadAsync(string objectKey, string providerUploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken);

    Task AbortMultipartUploadAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken);

    /// <summary>Returns object size and FilesIo metadata, or <c>null</c> when the object does not exist.</summary>
    Task<StoredObject?> HeadObjectAsync(string objectKey, CancellationToken cancellationToken);

    Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken);

    /// <summary>Cheap reachability probe used by the readiness check.</summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
}

/// <summary>Immutable metadata persisted with the object so shares survive API restarts.</summary>
public sealed record StoredObjectMetadata(string FileName, string ContentType, long Size, DateTimeOffset ExpiresAt);

/// <param name="ContentLength">Actual stored size in bytes.</param>
/// <param name="Metadata">FilesIo metadata, or <c>null</c> when the object was not written by FilesIo.</param>
public sealed record StoredObject(long ContentLength, StoredObjectMetadata? Metadata);

public sealed record UploadedPart(int PartNumber, string ETag, long Size);
