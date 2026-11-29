using FilesIo.Application.Abstractions;
using FilesIo.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FilesIo.Application.Uploads;

/// <summary>
/// Removes expired sessions (aborting their multipart uploads) and stale file records.
/// S3 lifecycle remains the backstop for objects and incomplete uploads.
/// </summary>
public sealed partial class ExpiredDataCleanup
{
    private const int BatchSize = 100;

    private readonly IUploadRepository _repository;
    private readonly IObjectStorage _storage;
    private readonly TimeProvider _timeProvider;
    private readonly UploadOptions _options;
    private readonly ILogger<ExpiredDataCleanup> _logger;

    public ExpiredDataCleanup(
        IUploadRepository repository,
        IObjectStorage storage,
        TimeProvider timeProvider,
        IOptions<UploadOptions> options,
        ILogger<ExpiredDataCleanup> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _repository = repository;
        _storage = storage;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<(int Sessions, int Files)> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var sessions = await _repository.ListSessionsForCleanupAsync(now, _options.CompletedSessionRetention, BatchSize, cancellationToken).ConfigureAwait(false);
        var removed = 0;
        foreach (var session in sessions)
        {
            if (session.State == UploadState.Uploading)
            {
                try
                {
                    await _storage.AbortMultipartUploadAsync(session.ObjectKey, session.ProviderUploadId, cancellationToken).ConfigureAwait(false);
                }
                catch (ObjectStorageException ex) when (ex.Kind == ObjectStorageErrorKind.NotFound)
                {
                    // Already gone.
                }
                catch (ObjectStorageException ex)
                {
                    // Keep the row and retry next run; lifecycle is the backstop.
                    LogAbortFailed(_logger, ex);
                    continue;
                }
            }

            await _repository.DeleteSessionAsync(session.UploadId, cancellationToken).ConfigureAwait(false);
            removed++;
        }

        // File rows are kept past logical expiry so the API can answer 410 instead of 404 for a while.
        var files = await _repository.DeleteFilesExpiredBeforeAsync(now - _options.ExpiredFileRecordRetention, cancellationToken).ConfigureAwait(false);
        if (removed > 0 || files > 0)
        {
            LogCleaned(_logger, removed, files);
        }

        return (removed, files);
    }

    [LoggerMessage(EventId = 3000, Level = LogLevel.Information, Message = "Cleanup removed {Sessions} sessions and {Files} file records")]
    private static partial void LogCleaned(ILogger logger, int sessions, int files);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning, Message = "Cleanup could not abort an expired multipart upload")]
    private static partial void LogAbortFailed(ILogger logger, Exception exception);
}
