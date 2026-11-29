using FilesIo.Application.Abstractions;
using FilesIo.Application.Common;
using FilesIo.Application.Options;
using FilesIo.Application.Security;

namespace FilesIo.UnitTests;

public sealed class FileShareServiceTests : IDisposable
{
    private readonly UploadFixture _f = new();

    public void Dispose() => _f.Dispose();

    private async Task<string> CompleteUploadAsync(long size = 20 * UploadOptions.MiB)
    {
        var (upload, parts) = await _f.UploadAllAsync(size);
        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!.ShareToken;
    }

    [Fact]
    public async Task Metadata_reflects_the_completed_upload()
    {
        var token = await CompleteUploadAsync();

        var metadata = await _f.Shares.GetMetadataAsync(token, CancellationToken.None);

        Assert.True(metadata.IsSuccess);
        Assert.Equal("report.pdf", metadata.Value!.FileName);
        Assert.Equal(20 * UploadOptions.MiB, metadata.Value.Size);
        Assert.Equal("application/pdf", metadata.Value.ContentType);
        Assert.Equal(UploadFixture.Start + _f.Options.FileLifetime, metadata.Value.ExpiresAt);
    }

    [Fact]
    public async Task Share_survives_api_restart()
    {
        var token = await CompleteUploadAsync();

        var afterRestart = _f.CreateShareService();
        var metadata = await afterRestart.GetMetadataAsync(token, CancellationToken.None);

        Assert.True(metadata.IsSuccess);
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("")]
    [InlineData("../../../../etc/passwd")]
    public async Task Malformed_tokens_are_not_found_without_storage_calls(string token)
    {
        _f.Storage.Unavailable = true; // would surface as Unavailable if storage were called

        var result = await _f.Shares.GetMetadataAsync(token, CancellationToken.None);

        Assert.Equal(ErrorKind.NotFound, result.Error?.Kind);
    }

    [Fact]
    public async Task Unknown_token_is_not_found()
    {
        var result = await _f.Shares.CreateDownloadUrlAsync(SecureTokens.NewToken(), CancellationToken.None);
        Assert.Equal(ErrorKind.NotFound, result.Error?.Kind);
    }

    [Fact]
    public async Task Upload_token_or_incomplete_upload_does_not_grant_access()
    {
        var upload = await _f.InitiateAsync(10);

        var byUploadToken = await _f.Shares.GetMetadataAsync(upload.UploadToken, CancellationToken.None);

        Assert.Equal(ErrorKind.NotFound, byUploadToken.Error?.Kind);
    }

    [Fact]
    public async Task Expired_file_is_gone_even_if_storage_still_has_it()
    {
        var token = await CompleteUploadAsync();
        _f.Time.Advance(_f.Options.FileLifetime);

        var metadata = await _f.Shares.GetMetadataAsync(token, CancellationToken.None);
        var download = await _f.Shares.CreateDownloadUrlAsync(token, CancellationToken.None);

        Assert.Equal(ErrorKind.Gone, metadata.Error?.Kind);
        Assert.Equal(ErrorKind.Gone, download.Error?.Kind);
    }

    [Fact]
    public async Task Download_url_lifetime_is_short_and_capped_by_file_expiry()
    {
        var token = await CompleteUploadAsync();
        var fileExpiry = UploadFixture.Start + _f.Options.FileLifetime;

        var early = await _f.Shares.CreateDownloadUrlAsync(token, CancellationToken.None);
        Assert.Equal(_f.Time.GetUtcNow() + _f.ShareOptions.DownloadUrlLifetime, early.Value!.ExpiresAt);

        _f.Time.SetUtcNow(fileExpiry - TimeSpan.FromMinutes(1));
        var late = await _f.Shares.CreateDownloadUrlAsync(token, CancellationToken.None);
        Assert.Equal(fileExpiry, late.Value!.ExpiresAt);
    }

    [Fact]
    public async Task Objects_in_storage_without_a_published_record_are_not_served()
    {
        // e.g. an object written directly to the bucket, or one whose verification failed.
        var token = SecureTokens.NewToken();
        _f.Storage.PutObject(SecureTokens.ObjectKeyForShareToken(token),
            new StoredObject(10, new StoredObjectMetadata("a", "text/plain", 10, UploadFixture.Start.AddDays(1))));

        Assert.Equal(ErrorKind.NotFound, (await _f.Shares.GetMetadataAsync(token, CancellationToken.None)).Error?.Kind);
    }

    [Fact]
    public async Task Metadata_does_not_depend_on_storage_availability()
    {
        var token = await CompleteUploadAsync();
        _f.Storage.Unavailable = true;

        var result = await _f.Shares.GetMetadataAsync(token, CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Database_holds_no_usable_share_token_after_cleanup()
    {
        var token = await CompleteUploadAsync();
        _f.Time.Advance(_f.Options.CompletedSessionRetention);

        await _f.Cleanup.RunOnceAsync(CancellationToken.None);

        // The share still works (looked up by one-way hash) while the session row with the plaintext token is gone.
        Assert.True((await _f.Shares.GetMetadataAsync(token, CancellationToken.None)).IsSuccess);
        Assert.Empty(await _f.Repository.ListSessionsForCleanupAsync(_f.Time.GetUtcNow().AddYears(1), TimeSpan.Zero, 10, CancellationToken.None));
    }
}
