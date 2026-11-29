using FilesIo.Application.Uploads;

namespace FilesIo.Application.Abstractions;

/// <summary>
/// Persistence port for upload sessions and published files (SQLite in Infrastructure).
/// Single-instance assumption: per-session mutual exclusion is provided in-process by the application.
/// </summary>
public interface IUploadRepository
{
    Task<int> CountActiveSessionsAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task AddSessionAsync(UploadSessionRecord session, CancellationToken cancellationToken);

    Task<UploadSessionRecord?> FindSessionAsync(string uploadId, CancellationToken cancellationToken);

    Task SetSessionStateAsync(string uploadId, UploadState state, CancellationToken cancellationToken);

    /// <summary>Atomically marks the session completed and publishes the file record.</summary>
    Task CompleteSessionAsync(string uploadId, DateTimeOffset completedAt, StoredFileRecord file, CancellationToken cancellationToken);

    Task DeleteSessionAsync(string uploadId, CancellationToken cancellationToken);

    Task<StoredFileRecord?> FindFileAsync(string objectKey, CancellationToken cancellationToken);

    /// <summary>
    /// Sessions to clean up: uploading/failed sessions past their expiry and completed sessions past retention.
    /// </summary>
    Task<IReadOnlyList<UploadSessionRecord>> ListSessionsForCleanupAsync(
        DateTimeOffset now, TimeSpan completedRetention, int limit, CancellationToken cancellationToken);

    /// <summary>Deletes file records whose expiry is before <paramref name="cutoff"/>; returns the number removed.</summary>
    Task<int> DeleteFilesExpiredBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}

/// <summary>Persisted upload session. <see cref="ShareToken"/> is kept only until the session is cleaned up after completion.</summary>
public sealed record UploadSessionRecord(
    string UploadId,
    byte[] CapabilityHash,
    string ShareToken,
    string ObjectKey,
    string ProviderUploadId,
    string FileName,
    string ContentType,
    long Size,
    long PartSize,
    int PartCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset FileExpiresAt,
    UploadState State,
    DateTimeOffset? CompletedAt)
{
    public PartPlan Plan => new(Size, PartSize, PartCount);
}

/// <summary>Published file. Keyed by the one-way object key, so the database never holds a usable share token for it.</summary>
public sealed record StoredFileRecord(
    string ObjectKey,
    string FileName,
    string ContentType,
    long Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);
