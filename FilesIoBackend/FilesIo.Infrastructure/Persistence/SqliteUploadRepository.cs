using FilesIo.Application.Abstractions;
using FilesIo.Application.Uploads;
using Microsoft.EntityFrameworkCore;

namespace FilesIo.Infrastructure.Persistence;

internal sealed class SqliteUploadRepository(IDbContextFactory<FilesIoDbContext> contexts) : IUploadRepository
{
    public async Task<int> CountActiveSessionsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UploadSessions.CountAsync(s => s.State == UploadState.Uploading && s.ExpiresAt > now, cancellationToken).ConfigureAwait(false);
    }

    public async Task AddSessionAsync(UploadSessionRecord session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.UploadSessions.Add(ToEntity(session));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UploadSessionRecord?> FindSessionAsync(string uploadId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.UploadSessions.AsNoTracking().FirstOrDefaultAsync(s => s.UploadId == uploadId, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task SetSessionStateAsync(string uploadId, UploadState state, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.UploadSessions.Where(s => s.UploadId == uploadId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.State, state), cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteSessionAsync(string uploadId, DateTimeOffset completedAt, StoredFileRecord file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var updated = await db.UploadSessions
            .Where(s => s.UploadId == uploadId && s.State == UploadState.Uploading)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.State, UploadState.Completed).SetProperty(s => s.CompletedAt, completedAt), cancellationToken)
            .ConfigureAwait(false);
        if (updated != 1)
        {
            throw new InvalidOperationException("Upload session is not in the uploading state.");
        }

        db.Files.Add(new FileEntity
        {
            ObjectKey = file.ObjectKey,
            FileName = file.FileName,
            ContentType = file.ContentType,
            Size = file.Size,
            CreatedAt = file.CreatedAt,
            ExpiresAt = file.ExpiresAt,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteSessionAsync(string uploadId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.UploadSessions.Where(s => s.UploadId == uploadId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredFileRecord?> FindFileAsync(string objectKey, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.ObjectKey == objectKey, cancellationToken).ConfigureAwait(false);
        return f is null ? null : new StoredFileRecord(f.ObjectKey, f.FileName, f.ContentType, f.Size, f.CreatedAt, f.ExpiresAt);
    }

    public async Task<IReadOnlyList<UploadSessionRecord>> ListSessionsForCleanupAsync(
        DateTimeOffset now, TimeSpan completedRetention, int limit, CancellationToken cancellationToken)
    {
        var completedBefore = now - completedRetention;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entities = await db.UploadSessions.AsNoTracking()
            .Where(s => (s.State != UploadState.Completed && s.ExpiresAt <= now)
                || (s.State == UploadState.Completed && s.CompletedAt <= completedBefore))
            .OrderBy(s => s.ExpiresAt)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return entities.Select(ToRecord).ToList();
    }

    public async Task<int> DeleteFilesExpiredBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Files.Where(f => f.ExpiresAt < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static UploadSessionEntity ToEntity(UploadSessionRecord s) => new()
    {
        UploadId = s.UploadId,
        CapabilityHash = s.CapabilityHash,
        ShareToken = s.ShareToken,
        ObjectKey = s.ObjectKey,
        ProviderUploadId = s.ProviderUploadId,
        FileName = s.FileName,
        ContentType = s.ContentType,
        Size = s.Size,
        PartSize = s.PartSize,
        PartCount = s.PartCount,
        CreatedAt = s.CreatedAt,
        ExpiresAt = s.ExpiresAt,
        FileExpiresAt = s.FileExpiresAt,
        State = s.State,
        CompletedAt = s.CompletedAt,
    };

    private static UploadSessionRecord ToRecord(UploadSessionEntity e) => new(
        e.UploadId, e.CapabilityHash, e.ShareToken, e.ObjectKey, e.ProviderUploadId, e.FileName, e.ContentType,
        e.Size, e.PartSize, e.PartCount, e.CreatedAt, e.ExpiresAt, e.FileExpiresAt, e.State, e.CompletedAt);
}
