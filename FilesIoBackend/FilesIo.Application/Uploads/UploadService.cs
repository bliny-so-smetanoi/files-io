using System.Diagnostics;
using FilesIo.Application.Abstractions;
using FilesIo.Application.Common;
using FilesIo.Application.Options;
using FilesIo.Application.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FilesIo.Application.Uploads;

/// <summary>
/// Upload use cases. File bytes never pass through this service: the browser PUTs parts to storage
/// with presigned URLs, and completion is verified against what storage actually holds.
/// Sessions are persisted in the repository, so an in-progress upload survives an API restart.
/// </summary>
public sealed partial class UploadService : IDisposable
{
    /// <summary>Upper bound for storage calls made after completion has started, independent of the client connection.</summary>
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromMinutes(2);

    private readonly IObjectStorage _storage;
    private readonly IUploadRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly UploadOptions _options;
    private readonly ShareOptions _shareOptions;
    private readonly ILogger<UploadService> _logger;
    private readonly SessionLocks _locks = new();

    /// <summary>Serializes the capacity re-check and insert (database only, no network I/O inside).</summary>
    private readonly SemaphoreSlim _capacityGate = new(1, 1);

    public UploadService(
        IObjectStorage storage,
        IUploadRepository repository,
        TimeProvider timeProvider,
        IOptions<UploadOptions> options,
        IOptions<ShareOptions> shareOptions,
        ILogger<UploadService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(shareOptions);
        _storage = storage;
        _repository = repository;
        _timeProvider = timeProvider;
        _options = options.Value;
        _shareOptions = shareOptions.Value;
        _logger = logger;
    }

    public void Dispose()
    {
        _locks.Dispose();
        _capacityGate.Dispose();
    }

    public async Task<Result<InitiateUploadResponse>> InitiateAsync(InitiateUploadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (FileNameRules.ValidateFileName(request.FileName, _options.MaxFileNameLength) is { } nameError)
        {
            errors["fileName"] = [nameError];
        }

        if (request.Size <= 0)
        {
            errors["size"] = ["Size must be greater than zero. Empty files are not supported."];
        }
        else if (request.Size > _options.MaxFileSizeBytes)
        {
            errors["size"] = [$"Size must be at most {_options.MaxFileSizeBytes} bytes."];
        }

        var contentType = FileNameRules.NormalizeContentType(request.ContentType);
        if (contentType is null)
        {
            errors["contentType"] = ["Content type must be a valid MIME type such as 'application/pdf'."];
        }

        if (errors.Count > 0)
        {
            return AppError.Validation(errors);
        }

        var now = Now();
        if (await _repository.CountActiveSessionsAsync(now, cancellationToken).ConfigureAwait(false) >= _options.MaxActiveSessions)
        {
            LogCapacityExceeded(_logger);
            return CapacityExceeded;
        }

        var plan = PartPlan.Create(request.Size, _options.PartSizeBytes);
        var shareToken = SecureTokens.NewToken();
        var uploadToken = SecureTokens.NewToken();
        var objectKey = SecureTokens.ObjectKeyForShareToken(shareToken);
        var fileExpiresAt = now + _options.FileLifetime;
        var metadata = new StoredObjectMetadata(request.FileName!, contentType!, request.Size, fileExpiresAt);

        var started = Stopwatch.GetTimestamp();
        string providerUploadId;
        try
        {
            providerUploadId = await _storage.CreateMultipartUploadAsync(objectKey, metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectStorageException ex)
        {
            LogStorageFailure(_logger, "initiate", ex);
            return AppError.StorageUnavailable;
        }

        var session = new UploadSessionRecord(
            UploadId: SecureTokens.NewId(),
            CapabilityHash: SecureTokens.Hash(uploadToken),
            ShareToken: shareToken,
            ObjectKey: objectKey,
            ProviderUploadId: providerUploadId,
            FileName: metadata.FileName,
            ContentType: metadata.ContentType,
            Size: plan.FileSize,
            PartSize: plan.PartSize,
            PartCount: plan.PartCount,
            CreatedAt: now,
            ExpiresAt: now + _options.SessionLifetime,
            FileExpiresAt: fileExpiresAt,
            State: UploadState.Uploading,
            CompletedAt: null);

        var added = false;
        await _capacityGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // Re-check under the gate: concurrent initiations must not exceed the bound.
            if (await _repository.CountActiveSessionsAsync(now, CancellationToken.None).ConfigureAwait(false) < _options.MaxActiveSessions)
            {
                await _repository.AddSessionAsync(session, CancellationToken.None).ConfigureAwait(false);
                added = true;
            }
        }
        finally
        {
            _capacityGate.Release();
        }

        if (!added)
        {
            await TryAbortInStorageAsync(session).ConfigureAwait(false);
            LogCapacityExceeded(_logger);
            return CapacityExceeded;
        }

        var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LogInitiated(_logger, session.UploadId, plan.PartCount, elapsedMs);
        return new InitiateUploadResponse(session.UploadId, uploadToken, plan.PartSize, plan.PartCount, session.ExpiresAt);
    }

    public async Task<Result<IReadOnlyList<PartUrlResponse>>> CreatePartUrlsAsync(
        string uploadId, string? uploadToken, PartUrlsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var lookup = await FindSessionAsync(uploadId, uploadToken, cancellationToken).ConfigureAwait(false);
        if (!lookup.IsSuccess)
        {
            return lookup.Error!;
        }

        var session = lookup.Value!;
        if (session.State != UploadState.Uploading)
        {
            return InvalidState(session.State);
        }

        var numbers = request.PartNumbers;
        if (numbers is null || numbers.Count == 0)
        {
            return AppError.Validation("partNumbers", "At least one part number is required.");
        }

        if (numbers.Count > _options.MaxPartUrlsPerRequest)
        {
            return AppError.Validation("partNumbers", $"At most {_options.MaxPartUrlsPerRequest} part numbers per request.");
        }

        if (numbers.Any(n => n < 1 || n > session.PartCount))
        {
            return AppError.Validation("partNumbers", $"Part numbers must be between 1 and {session.PartCount}.");
        }

        if (numbers.Distinct().Count() != numbers.Count)
        {
            return AppError.Validation("partNumbers", "Part numbers must be unique.");
        }

        var urlExpiresAt = Min(Now() + _options.PartUrlLifetime, session.ExpiresAt);
        var result = new List<PartUrlResponse>(numbers.Count);
        try
        {
            foreach (var partNumber in numbers)
            {
                var url = await _storage.CreateUploadPartUrlAsync(
                    session.ObjectKey, session.ProviderUploadId, partNumber, urlExpiresAt, cancellationToken).ConfigureAwait(false);
                result.Add(new PartUrlResponse(partNumber, url, urlExpiresAt));
            }
        }
        catch (ObjectStorageException ex)
        {
            LogStorageFailure(_logger, "presign_parts", ex);
            return AppError.StorageUnavailable;
        }

        LogPartUrlsIssued(_logger, session.UploadId, result.Count);
        return result;
    }

    public async Task<Result<CompleteUploadResponse>> CompleteAsync(
        string uploadId, string? uploadToken, IReadOnlyList<CompletedPartRequest>? parts, CancellationToken cancellationToken)
    {
        if ((await FindSessionAsync(uploadId, uploadToken, cancellationToken).ConfigureAwait(false)) is { IsSuccess: false } early)
        {
            return early.Error!;
        }

        var gate = _locks.For(uploadId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-read under the lock: a concurrent request may have completed or aborted the session.
            var lookup = await FindSessionAsync(uploadId, uploadToken, cancellationToken).ConfigureAwait(false);
            if (!lookup.IsSuccess)
            {
                return lookup.Error!;
            }

            var session = lookup.Value!;
            switch (session.State)
            {
                case UploadState.Completed:
                    // Duplicate completion (e.g. client retry after a lost response) is idempotent.
                    return ShareResponse(session);
                case UploadState.Aborted:
                case UploadState.Failed:
                    return InvalidState(session.State);
            }

            var claimed = ValidateClaimedParts(session.Plan, parts);
            if (!claimed.IsSuccess)
            {
                return claimed.Error!;
            }

            // From here on, finish the storage work even if the client disconnects, bounded by a timeout.
            using var completionCts = new CancellationTokenSource(CompletionTimeout, _timeProvider);
            return await CompleteLockedAsync(session, claimed.Value!, completionCts.Token).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<Result<Unit>> AbortAsync(string uploadId, string? uploadToken, CancellationToken cancellationToken)
    {
        if ((await FindSessionAsync(uploadId, uploadToken, cancellationToken).ConfigureAwait(false)) is { IsSuccess: false } early)
        {
            return early.Error!;
        }

        var gate = _locks.For(uploadId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var lookup = await FindSessionAsync(uploadId, uploadToken, cancellationToken).ConfigureAwait(false);
            if (!lookup.IsSuccess)
            {
                return lookup.Error!;
            }

            var session = lookup.Value!;
            if (session.State == UploadState.Completed)
            {
                return new AppError(ErrorKind.Conflict, "upload_completed", "The upload is already completed and cannot be aborted.");
            }

            if (session.State == UploadState.Uploading)
            {
                try
                {
                    await _storage.AbortMultipartUploadAsync(session.ObjectKey, session.ProviderUploadId, cancellationToken).ConfigureAwait(false);
                }
                catch (ObjectStorageException ex) when (ex.Kind == ObjectStorageErrorKind.NotFound)
                {
                    // Already gone in storage; treat as aborted.
                }
                catch (ObjectStorageException ex)
                {
                    LogStorageFailure(_logger, "abort", ex);
                    return AppError.StorageUnavailable;
                }
            }

            await _repository.DeleteSessionAsync(session.UploadId, CancellationToken.None).ConfigureAwait(false);
            LogAborted(_logger, session.UploadId);
            return Unit.Value;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<Result<CompleteUploadResponse>> CompleteLockedAsync(
        UploadSessionRecord session, IReadOnlyDictionary<int, string> claimedETags, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<UploadedPart> stored;
        try
        {
            stored = await _storage.ListPartsAsync(session.ObjectKey, session.ProviderUploadId, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectStorageException ex) when (ex.Kind == ObjectStorageErrorKind.NotFound)
        {
            // The multipart upload no longer exists: either an earlier ambiguous completion succeeded, or it was aborted/cleaned up.
            return await ResolveFromStoredObjectAsync(session, started, multipartGone: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectStorageException or OperationCanceledException)
        {
            LogStorageFailure(_logger, "list_parts", ex);
            return AppError.StorageUnavailable;
        }

        var mismatch = VerifyStoredParts(session.Plan, claimedETags, stored);
        if (mismatch is not null)
        {
            LogPartsMismatch(_logger, session.UploadId, mismatch);
            return new AppError(ErrorKind.Conflict, "parts_mismatch", mismatch);
        }

        var ordered = stored.OrderBy(p => p.PartNumber).ToList();
        try
        {
            await _storage.CompleteMultipartUploadAsync(session.ObjectKey, session.ProviderUploadId, ordered, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectStorageException or OperationCanceledException)
        {
            // Outcome is ambiguous (e.g. timeout after S3 completed): decide by the actual object state.
            LogStorageFailure(_logger, "complete", ex);
        }

        return await ResolveFromStoredObjectAsync(session, started, multipartGone: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finalizes the session based on HeadObject. Never publishes a share unless the stored object is verified.</summary>
    private async Task<Result<CompleteUploadResponse>> ResolveFromStoredObjectAsync(
        UploadSessionRecord session, long started, bool multipartGone, CancellationToken cancellationToken)
    {
        StoredObject? head;
        try
        {
            head = await _storage.HeadObjectAsync(session.ObjectKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectStorageException or OperationCanceledException)
        {
            LogStorageFailure(_logger, "head_object", ex);
            return AppError.StorageUnavailable;
        }

        if (head is null)
        {
            if (multipartGone)
            {
                // Neither the multipart upload nor the object exists (aborted externally or cleaned up by lifecycle).
                await _repository.SetSessionStateAsync(session.UploadId, UploadState.Failed, CancellationToken.None).ConfigureAwait(false);
                return new AppError(ErrorKind.Conflict, "upload_lost", "The upload no longer exists in storage. Start a new upload.");
            }

            // Retrying may still succeed while the multipart upload exists; ListParts tells on the next attempt.
            return AppError.StorageUnavailable;
        }

        if (head.ContentLength != session.Size)
        {
            LogSizeMismatch(_logger, session.UploadId, head.ContentLength, session.Size);
            try
            {
                await _storage.DeleteObjectAsync(session.ObjectKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObjectStorageException or OperationCanceledException)
            {
                // Lifecycle expiration removes it later; it is unreachable because no file record is published.
                LogStorageFailure(_logger, "delete_unexpected", ex);
            }

            await _repository.SetSessionStateAsync(session.UploadId, UploadState.Failed, CancellationToken.None).ConfigureAwait(false);
            return new AppError(ErrorKind.Conflict, "size_mismatch", "The stored file size does not match the declared size. Start a new upload.");
        }

        var file = new StoredFileRecord(session.ObjectKey, session.FileName, session.ContentType, session.Size, session.CreatedAt, session.FileExpiresAt);
        await _repository.CompleteSessionAsync(session.UploadId, Now(), file, CancellationToken.None).ConfigureAwait(false);
        var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LogCompleted(_logger, session.UploadId, session.PartCount, elapsedMs);
        return ShareResponse(session);
    }

    private CompleteUploadResponse ShareResponse(UploadSessionRecord session) => new(
        session.ShareToken,
        new Uri(_shareOptions.PublicBaseUrl + session.ShareToken),
        session.FileExpiresAt);

    private static Result<IReadOnlyDictionary<int, string>> ValidateClaimedParts(PartPlan plan, IReadOnlyList<CompletedPartRequest>? parts)
    {
        if (parts is null || parts.Count == 0)
        {
            return AppError.Validation("parts", "Completed parts are required.");
        }

        if (parts.Count != plan.PartCount)
        {
            return AppError.Validation("parts", $"Expected exactly {plan.PartCount} parts.");
        }

        var claimed = new Dictionary<int, string>(parts.Count);
        foreach (var part in parts)
        {
            if (part is null || part.PartNumber < 1 || part.PartNumber > plan.PartCount)
            {
                return AppError.Validation("parts", $"Part numbers must be between 1 and {plan.PartCount}.");
            }

            var etag = NormalizeETag(part.ETag);
            if (etag.Length is 0 or > 128)
            {
                return AppError.Validation("parts", "Every part requires a valid ETag.");
            }

            if (!claimed.TryAdd(part.PartNumber, etag))
            {
                return AppError.Validation("parts", "Part numbers must be unique.");
            }
        }

        return claimed;
    }

    /// <summary>Compares the client's claims with what storage actually has. Returns a problem description or <c>null</c>.</summary>
    private static string? VerifyStoredParts(PartPlan plan, IReadOnlyDictionary<int, string> claimed, IReadOnlyList<UploadedPart> stored)
    {
        var byNumber = new Dictionary<int, UploadedPart>(stored.Count);
        foreach (var part in stored)
        {
            byNumber[part.PartNumber] = part;
        }

        if (byNumber.Keys.Any(n => n < 1 || n > plan.PartCount))
        {
            return "Storage contains unexpected part numbers.";
        }

        var missing = new List<int>();
        for (var partNumber = 1; partNumber <= plan.PartCount; partNumber++)
        {
            if (!byNumber.TryGetValue(partNumber, out var actual))
            {
                missing.Add(partNumber);
                continue;
            }

            if (actual.Size != plan.ExpectedPartSize(partNumber))
            {
                return $"Part {partNumber} has an unexpected size. Re-upload the part.";
            }

            if (!string.Equals(NormalizeETag(actual.ETag), claimed[partNumber], StringComparison.OrdinalIgnoreCase))
            {
                return $"Part {partNumber} ETag does not match storage. Re-upload the part.";
            }
        }

        return missing.Count == 0 ? null : $"Parts not uploaded yet: {string.Join(", ", missing.Take(20))}.";
    }

    private async Task<Result<UploadSessionRecord>> FindSessionAsync(string uploadId, string? uploadToken, CancellationToken cancellationToken)
    {
        if (!SecureTokens.IsWellFormedId(uploadId))
        {
            return AppError.UploadNotFound;
        }

        var session = await _repository.FindSessionAsync(uploadId, cancellationToken).ConfigureAwait(false);
        if (session is null || !SecureTokens.Matches(uploadToken, session.CapabilityHash))
        {
            // Same response for unknown session and wrong capability: existence is not revealed.
            return AppError.UploadNotFound;
        }

        if (session.State == UploadState.Uploading && Now() >= session.ExpiresAt)
        {
            return AppError.UploadExpired;
        }

        return session;
    }

    private async Task TryAbortInStorageAsync(UploadSessionRecord session)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30), _timeProvider);
            await _storage.AbortMultipartUploadAsync(session.ObjectKey, session.ProviderUploadId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectStorageException or OperationCanceledException)
        {
            // Lifecycle rule aborts incomplete multipart uploads after one day.
            LogStorageFailure(_logger, "abort_orphan", ex);
        }
    }

    /// <summary>Millisecond precision, matching what the database stores.</summary>
    private DateTimeOffset Now() => DateTimeOffset.FromUnixTimeMilliseconds(_timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

    private static AppError InvalidState(UploadState state) => new(
        ErrorKind.Conflict,
        "invalid_upload_state",
        state switch
        {
            UploadState.Completed => "The upload is already completed.",
            UploadState.Aborted => "The upload was aborted.",
            UploadState.Failed => "The upload failed verification. Start a new upload.",
            _ => "The upload is not in a valid state for this operation.",
        });

    private static readonly AppError CapacityExceeded =
        new(ErrorKind.CapacityExceeded, "capacity_exceeded", "Too many active uploads. Retry later.");

    private static string NormalizeETag(string? etag) => (etag ?? string.Empty).Trim().Trim('"');

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Upload {UploadId} initiated with {PartCount} parts in {ElapsedMs:0.0} ms")]
    private static partial void LogInitiated(ILogger logger, string uploadId, int partCount, double elapsedMs);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug, Message = "Upload {UploadId}: issued {Count} part URLs")]
    private static partial void LogPartUrlsIssued(ILogger logger, string uploadId, int count);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Upload {UploadId} completed with {PartCount} parts in {ElapsedMs:0.0} ms")]
    private static partial void LogCompleted(ILogger logger, string uploadId, int partCount, double elapsedMs);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Upload {UploadId} aborted")]
    private static partial void LogAborted(ILogger logger, string uploadId);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning, Message = "Upload {UploadId} parts verification failed: {Reason}")]
    private static partial void LogPartsMismatch(ILogger logger, string uploadId, string reason);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning, Message = "Upload {UploadId} stored size {ActualSize} differs from declared {ExpectedSize}; object deleted")]
    private static partial void LogSizeMismatch(ILogger logger, string uploadId, long actualSize, long expectedSize);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "Upload session capacity exceeded")]
    private static partial void LogCapacityExceeded(ILogger logger);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Error, Message = "Storage operation {Operation} failed")]
    private static partial void LogStorageFailure(ILogger logger, string operation, Exception exception);
}
