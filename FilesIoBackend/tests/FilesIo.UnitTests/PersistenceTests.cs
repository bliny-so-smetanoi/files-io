using FilesIo.Application.Common;
using FilesIo.Application.Options;
using FilesIo.Application.Uploads;

namespace FilesIo.UnitTests;

public sealed class PersistenceTests : IDisposable
{
    private const long MiB = UploadOptions.MiB;
    private readonly UploadFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Active_upload_survives_api_restart()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);

        var restarted = _f.CreateUploadService();
        var result = await restarted.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    [Fact]
    public async Task Duplicate_completion_after_restart_returns_the_same_share()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        var first = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        var second = await _f.CreateUploadService().CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal(first.Value, second.Value);
        Assert.Equal(1, _f.Storage.CompleteCalls);
    }

    [Fact]
    public async Task Upload_token_is_stored_only_as_hash()
    {
        var upload = await _f.InitiateAsync(10);

        var stored = await _f.Repository.FindSessionAsync(upload.UploadId, CancellationToken.None);

        Assert.NotNull(stored);
        Assert.Equal(32, stored.CapabilityHash.Length);
        Assert.DoesNotContain(upload.UploadToken, stored.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capacity_counts_only_active_uploads()
    {
        using var f = new UploadFixture(o => o.MaxActiveSessions = 1);
        var (upload, parts) = await f.UploadAllAsync(10);
        await f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        // The completed session no longer occupies a slot.
        var next = await f.Uploads.InitiateAsync(new InitiateUploadRequest("b.bin", 10, null), CancellationToken.None);

        Assert.True(next.IsSuccess);
    }

    [Fact]
    public async Task Expired_uploads_are_aborted_in_storage_and_removed()
    {
        var upload = await _f.InitiateAsync(10);
        var key = _f.Storage.SingleObjectKey();
        _f.Time.Advance(_f.Options.SessionLifetime);

        var (sessions, _) = await _f.Cleanup.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, sessions);
        Assert.False(_f.Storage.HasPendingUpload(key));
        Assert.Null(await _f.Repository.FindSessionAsync(upload.UploadId, CancellationToken.None));
    }

    [Fact]
    public async Task Cleanup_keeps_active_and_recently_completed_sessions()
    {
        var active = await _f.InitiateAsync(10);
        var (done, parts) = await _f.UploadAllAsync(10);
        await _f.Uploads.CompleteAsync(done.UploadId, done.UploadToken, parts, CancellationToken.None);

        var (sessions, files) = await _f.Cleanup.RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 0), (sessions, files));
        Assert.NotNull(await _f.Repository.FindSessionAsync(active.UploadId, CancellationToken.None));
        Assert.NotNull(await _f.Repository.FindSessionAsync(done.UploadId, CancellationToken.None));
    }

    [Fact]
    public async Task Cleanup_retries_when_storage_abort_fails()
    {
        var upload = await _f.InitiateAsync(10);
        _f.Time.Advance(_f.Options.SessionLifetime);
        _f.Storage.Unavailable = true;

        var (sessions, _) = await _f.Cleanup.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, sessions);
        Assert.NotNull(await _f.Repository.FindSessionAsync(upload.UploadId, CancellationToken.None));
    }

    [Fact]
    public async Task Expired_file_records_answer_gone_then_are_purged()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        var token = (await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None)).Value!.ShareToken;

        _f.Time.Advance(_f.Options.FileLifetime);
        await _f.Cleanup.RunOnceAsync(CancellationToken.None);
        Assert.Equal(ErrorKind.Gone, (await _f.Shares.GetMetadataAsync(token, CancellationToken.None)).Error?.Kind);

        _f.Time.Advance(_f.Options.ExpiredFileRecordRetention + TimeSpan.FromSeconds(1));
        var (_, files) = await _f.Cleanup.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, files);
        Assert.Equal(ErrorKind.NotFound, (await _f.Shares.GetMetadataAsync(token, CancellationToken.None)).Error?.Kind);
    }
}
