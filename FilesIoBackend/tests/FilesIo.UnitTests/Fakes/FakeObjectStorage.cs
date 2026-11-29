using System.Globalization;
using FilesIo.Application.Abstractions;

namespace FilesIo.Tests.Fakes;

/// <summary>In-memory S3 multipart simulation with failure injection. Shared by unit and integration tests.</summary>
public sealed class FakeObjectStorage : IObjectStorage
{
    private readonly object _gate = new();
    private readonly Dictionary<string, FakeUpload> _uploads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StoredObject> _objects = new(StringComparer.Ordinal);
    private int _etagCounter;

    public int CompleteCalls { get; private set; }

    public int AbortCalls { get; private set; }

    public int DeleteCalls { get; private set; }

    /// <summary>Complete the upload in storage, then throw (simulates a lost response).</summary>
    public bool ThrowAfterCompleting { get; set; }

    /// <summary>Throw before completing (transient failure).</summary>
    public bool ThrowOnComplete { get; set; }

    /// <summary>Throw on every call (outage).</summary>
    public bool Unavailable { get; set; }

    /// <summary>Adds bytes to the completed object (simulates a size mismatch S3 would not normally produce).</summary>
    public long CompletedSizeDelta { get; set; }

    /// <summary>Optional delay inside CompleteMultipartUpload to exercise concurrency.</summary>
    public TimeSpan CompleteDelay { get; set; }

    public Task<string> CreateMultipartUploadAsync(string objectKey, StoredObjectMetadata metadata, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        cancellationToken.ThrowIfCancellationRequested();
        var id = "aws-" + Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _uploads[id] = new FakeUpload(objectKey, metadata);
        }

        return Task.FromResult(id);
    }

    public Task<Uri> CreateUploadPartUrlAsync(string objectKey, string providerUploadId, int partNumber, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        var url = new Uri(string.Create(CultureInfo.InvariantCulture,
            $"https://fake-s3.test/{objectKey}?uploadId={providerUploadId}&partNumber={partNumber}&expires={expiresAt.ToUnixTimeSeconds()}"));
        return Task.FromResult(url);
    }

    public Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            var upload = GetUpload(providerUploadId);
            IReadOnlyList<UploadedPart> parts = upload.Parts.Values.OrderBy(p => p.PartNumber).ToList();
            return Task.FromResult(parts);
        }
    }

    public async Task CompleteMultipartUploadAsync(string objectKey, string providerUploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        if (CompleteDelay > TimeSpan.Zero)
        {
            await Task.Delay(CompleteDelay, cancellationToken);
        }

        lock (_gate)
        {
            CompleteCalls++;
            if (ThrowOnComplete)
            {
                throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "injected");
            }

            var upload = GetUpload(providerUploadId);
            var size = parts.Sum(p => upload.Parts[p.PartNumber].Size) + CompletedSizeDelta;
            _objects[upload.ObjectKey] = new StoredObject(size, upload.Metadata);
            _uploads.Remove(providerUploadId);
        }

        if (ThrowAfterCompleting)
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "injected after completion");
        }
    }

    public Task AbortMultipartUploadAsync(string objectKey, string providerUploadId, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            AbortCalls++;
            if (!_uploads.Remove(providerUploadId))
            {
                throw new ObjectStorageException(ObjectStorageErrorKind.NotFound, "NoSuchUpload");
            }
        }

        return Task.CompletedTask;
    }

    public Task<StoredObject?> HeadObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            return Task.FromResult(_objects.GetValueOrDefault(objectKey));
        }
    }

    public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            DeleteCalls++;
            _objects.Remove(objectKey);
        }

        return Task.CompletedTask;
    }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(!Unavailable);

    // ---- Test helpers (simulate the browser and external actors) ----

    /// <summary>Simulates the browser PUT of one part to its presigned URL; returns the ETag S3 would send.</summary>
    public string UploadPart(string objectKey, int partNumber, long size)
    {
        lock (_gate)
        {
            var upload = _uploads.Values.Single(u => u.ObjectKey == objectKey);
            var etag = $"\"etag-{++_etagCounter}\"";
            upload.Parts[partNumber] = new UploadedPart(partNumber, etag, size);
            return etag;
        }
    }

    /// <summary>Simulates the browser PUT using a presigned URL issued by this fake.</summary>
    public string UploadPart(Uri presignedUrl, long size)
    {
        var objectKey = presignedUrl.AbsolutePath.TrimStart('/');
        var query = presignedUrl.Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        return UploadPart(objectKey, int.Parse(query["partNumber"], CultureInfo.InvariantCulture), size);
    }

    public string SingleObjectKey()
    {
        lock (_gate)
        {
            return _uploads.Values.Select(u => u.ObjectKey).Concat(_objects.Keys).Distinct(StringComparer.Ordinal).Single();
        }
    }

    public bool HasPendingUpload(string objectKey)
    {
        lock (_gate)
        {
            return _uploads.Values.Any(u => u.ObjectKey == objectKey);
        }
    }

    public bool HasObject(string objectKey)
    {
        lock (_gate)
        {
            return _objects.ContainsKey(objectKey);
        }
    }

    /// <summary>Simulates lifecycle or a third party aborting the multipart upload.</summary>
    public void DropPendingUploads()
    {
        lock (_gate)
        {
            _uploads.Clear();
        }
    }

    public void PutObject(string objectKey, StoredObject stored)
    {
        lock (_gate)
        {
            _objects[objectKey] = stored;
        }
    }

    private FakeUpload GetUpload(string providerUploadId) =>
        _uploads.TryGetValue(providerUploadId, out var upload)
            ? upload
            : throw new ObjectStorageException(ObjectStorageErrorKind.NotFound, "NoSuchUpload");

    private void ThrowIfUnavailable()
    {
        if (Unavailable)
        {
            throw new ObjectStorageException(ObjectStorageErrorKind.Unavailable, "injected outage");
        }
    }

    private sealed record FakeUpload(string ObjectKey, StoredObjectMetadata Metadata)
    {
        public Dictionary<int, UploadedPart> Parts { get; } = [];
    }
}

public sealed class FakeDownloadUrlSigner : IDownloadUrlSigner
{
    public Task<Uri> CreateDownloadUrlAsync(string objectKey, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri(string.Create(CultureInfo.InvariantCulture, $"https://files.test/{objectKey}?Expires={expiresAt.ToUnixTimeSeconds()}&Signature=fake")));
}
