using FilesIo.Application.Abstractions;
using FilesIo.Application.Common;
using FilesIo.Application.Options;
using FilesIo.Application.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FilesIo.Application.Files;

public sealed record FileMetadataResponse(string FileName, long Size, string ContentType, DateTimeOffset ExpiresAt);

public sealed record DownloadUrlResponse(Uri Url, DateTimeOffset ExpiresAt);

/// <summary>Read side of a share. File records are persisted, so completed shares survive API restarts.</summary>
public sealed partial class FileShareService
{
    private readonly IUploadRepository _repository;
    private readonly IDownloadUrlSigner _signer;
    private readonly TimeProvider _timeProvider;
    private readonly ShareOptions _options;
    private readonly ILogger<FileShareService> _logger;

    public FileShareService(
        IUploadRepository repository,
        IDownloadUrlSigner signer,
        TimeProvider timeProvider,
        IOptions<ShareOptions> options,
        ILogger<FileShareService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _repository = repository;
        _signer = signer;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<Result<FileMetadataResponse>> GetMetadataAsync(string shareToken, CancellationToken cancellationToken)
    {
        var lookup = await FindAsync(shareToken, cancellationToken).ConfigureAwait(false);
        if (!lookup.IsSuccess)
        {
            return lookup.Error!;
        }

        var file = lookup.Value!;
        return new FileMetadataResponse(file.FileName, file.Size, file.ContentType, file.ExpiresAt);
    }

    public async Task<Result<DownloadUrlResponse>> CreateDownloadUrlAsync(string shareToken, CancellationToken cancellationToken)
    {
        var lookup = await FindAsync(shareToken, cancellationToken).ConfigureAwait(false);
        if (!lookup.IsSuccess)
        {
            return lookup.Error!;
        }

        var file = lookup.Value!;
        var expiresAt = _timeProvider.GetUtcNow() + _options.DownloadUrlLifetime;
        if (expiresAt > file.ExpiresAt)
        {
            expiresAt = file.ExpiresAt;
        }

        try
        {
            var url = await _signer.CreateDownloadUrlAsync(file.ObjectKey, expiresAt, cancellationToken).ConfigureAwait(false);
            LogDownloadIssued(_logger);
            return new DownloadUrlResponse(url, expiresAt);
        }
        catch (ObjectStorageException ex)
        {
            LogSigningFailed(_logger, ex);
            return AppError.StorageUnavailable;
        }
    }

    private async Task<Result<StoredFileRecord>> FindAsync(string shareToken, CancellationToken cancellationToken)
    {
        if (!SecureTokens.IsWellFormedToken(shareToken))
        {
            return AppError.FileNotFound;
        }

        var file = await _repository.FindFileAsync(SecureTokens.ObjectKeyForShareToken(shareToken), cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return AppError.FileNotFound;
        }

        // Logical expiry is enforced here; S3 lifecycle deletion is asynchronous and may lag by up to a day.
        return _timeProvider.GetUtcNow() >= file.ExpiresAt ? AppError.FileExpired : file;
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Information, Message = "Download URL issued")]
    private static partial void LogDownloadIssued(ILogger logger);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Error, Message = "Download URL signing failed")]
    private static partial void LogSigningFailed(ILogger logger, Exception exception);
}
