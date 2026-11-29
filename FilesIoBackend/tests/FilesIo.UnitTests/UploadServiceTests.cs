using FilesIo.Application.Common;
using FilesIo.Application.Options;
using FilesIo.Application.Security;
using FilesIo.Application.Uploads;

namespace FilesIo.UnitTests;

public sealed class UploadServiceTests : IDisposable
{
    private const long MiB = UploadOptions.MiB;
    private readonly UploadFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Initiate_returns_plan_tokens_and_session_expiry()
    {
        var upload = await _f.InitiateAsync(40 * MiB);

        Assert.True(SecureTokens.IsWellFormedId(upload.UploadId));
        Assert.True(SecureTokens.IsWellFormedToken(upload.UploadToken));
        Assert.Equal(16 * MiB, upload.PartSize);
        Assert.Equal(3, upload.PartCount);
        Assert.Equal(UploadFixture.Start + _f.Options.SessionLifetime, upload.ExpiresAt);
        // Object key is derived from a secret share token, never from the file name.
        Assert.StartsWith("files/", _f.Storage.SingleObjectKey(), StringComparison.Ordinal);
        Assert.DoesNotContain("report", _f.Storage.SingleObjectKey(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", 10, "application/pdf", "fileName")]
    [InlineData("../etc/passwd", 10, "application/pdf", "fileName")]
    [InlineData("a\\b.txt", 10, "application/pdf", "fileName")]
    [InlineData("ok.txt", 0, "text/plain", "size")]
    [InlineData("ok.txt", -5, "text/plain", "size")]
    [InlineData("ok.txt", 2147483649, "text/plain", "size")]
    [InlineData("ok.txt", 10, "not a mime", "contentType")]
    [InlineData("ok.txt", 10, "text/html; charset=utf-8", "contentType")]
    public async Task Initiate_rejects_invalid_input(string fileName, long size, string contentType, string field)
    {
        var result = await _f.Uploads.InitiateAsync(new InitiateUploadRequest(fileName, size, contentType), CancellationToken.None);

        Assert.Equal(ErrorKind.Validation, result.Error?.Kind);
        Assert.Contains(field, result.Error!.Errors!.Keys);
    }

    [Fact]
    public async Task Default_limit_is_40_MiB_inclusive()
    {
        Assert.Equal(40 * MiB, new UploadOptions().MaxFileSizeBytes);

        var atLimit = await _f.Uploads.InitiateAsync(new InitiateUploadRequest("max.bin", 40 * MiB, null), CancellationToken.None);
        var overLimit = await _f.Uploads.InitiateAsync(new InitiateUploadRequest("big.bin", (40 * MiB) + 1, null), CancellationToken.None);

        Assert.True(atLimit.IsSuccess);
        Assert.Equal(3, atLimit.Value!.PartCount); // 16 + 16 + 8 MiB
        Assert.Equal(ErrorKind.Validation, overLimit.Error?.Kind);
        Assert.Contains("41943040", overLimit.Error!.Errors!["size"][0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Initiate_defaults_missing_content_type()
    {
        var result = await _f.Uploads.InitiateAsync(new InitiateUploadRequest("a.bin", 10, null), CancellationToken.None);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Initiate_rejects_when_session_capacity_is_reached()
    {
        using var f = new UploadFixture(o => o.MaxActiveSessions = 1);
        await f.InitiateAsync(10);

        var second = await f.Uploads.InitiateAsync(new InitiateUploadRequest("b.bin", 10, null), CancellationToken.None);

        Assert.Equal(ErrorKind.CapacityExceeded, second.Error?.Kind);
    }

    [Fact]
    public async Task Initiate_maps_storage_outage_to_unavailable()
    {
        _f.Storage.Unavailable = true;
        var result = await _f.Uploads.InitiateAsync(new InitiateUploadRequest("a.bin", 10, null), CancellationToken.None);
        Assert.Equal(ErrorKind.Unavailable, result.Error?.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-token")]
    public async Task Mutations_require_matching_capability(string? token)
    {
        var upload = await _f.InitiateAsync(10);
        var badToken = token == "wrong-token" ? SecureTokens.NewToken() : token;

        var parts = await _f.Uploads.CreatePartUrlsAsync(upload.UploadId, badToken, new PartUrlsRequest([1]), CancellationToken.None);
        var complete = await _f.Uploads.CompleteAsync(upload.UploadId, badToken, [new CompletedPartRequest(1, "x")], CancellationToken.None);
        var abort = await _f.Uploads.AbortAsync(upload.UploadId, badToken, CancellationToken.None);

        Assert.Equal(ErrorKind.NotFound, parts.Error?.Kind);
        Assert.Equal(ErrorKind.NotFound, complete.Error?.Kind);
        Assert.Equal(ErrorKind.NotFound, abort.Error?.Kind);
    }

    [Fact]
    public async Task Unknown_or_malformed_upload_id_is_not_found()
    {
        var upload = await _f.InitiateAsync(10);

        var unknown = await _f.Uploads.CreatePartUrlsAsync(SecureTokens.NewId(), upload.UploadToken, new PartUrlsRequest([1]), CancellationToken.None);
        var malformed = await _f.Uploads.CreatePartUrlsAsync("../../x", upload.UploadToken, new PartUrlsRequest([1]), CancellationToken.None);

        Assert.Equal(ErrorKind.NotFound, unknown.Error?.Kind);
        Assert.Equal(ErrorKind.NotFound, malformed.Error?.Kind);
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 4 })]
    [InlineData(new[] { 1, 1 })]
    public async Task Part_urls_reject_invalid_part_numbers(int[] numbers)
    {
        var upload = await _f.InitiateAsync(40 * MiB);
        var result = await _f.Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest(numbers), CancellationToken.None);
        Assert.Equal(ErrorKind.Validation, result.Error?.Kind);
    }

    [Fact]
    public async Task Part_urls_are_bounded_per_request()
    {
        using var f = new UploadFixture(o => o.MaxPartUrlsPerRequest = 2);
        var upload = await f.InitiateAsync(40 * MiB);

        var result = await f.Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest([1, 2, 3]), CancellationToken.None);

        Assert.Equal(ErrorKind.Validation, result.Error?.Kind);
    }

    [Fact]
    public async Task Part_url_lifetime_is_short_and_capped_by_session_expiry()
    {
        var upload = await _f.InitiateAsync(10);

        var fresh = await _f.Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest([1]), CancellationToken.None);
        Assert.Equal(UploadFixture.Start + _f.Options.PartUrlLifetime, fresh.Value![0].ExpiresAt);

        _f.Time.SetUtcNow(upload.ExpiresAt - TimeSpan.FromMinutes(2));
        var late = await _f.Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest([1]), CancellationToken.None);
        Assert.Equal(upload.ExpiresAt, late.Value![0].ExpiresAt);
    }

    [Fact]
    public async Task Complete_verifies_parts_and_returns_share()
    {
        var (upload, parts) = await _f.UploadAllAsync(40 * MiB);

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(SecureTokens.IsWellFormedToken(result.Value!.ShareToken));
        Assert.Equal(new Uri("https://app.test/f/" + result.Value.ShareToken), result.Value.ShareUrl);
        Assert.Equal(UploadFixture.Start + _f.Options.FileLifetime, result.Value.ExpiresAt);
        Assert.True(_f.Storage.HasObject(SecureTokens.ObjectKeyForShareToken(result.Value.ShareToken)));
    }

    [Fact]
    public async Task Complete_accepts_parts_in_any_order_and_unquoted_etags()
    {
        var (upload, parts) = await _f.UploadAllAsync(40 * MiB);
        var shuffled = parts.AsEnumerable().Reverse().Select(p => p with { ETag = p.ETag!.Trim('"') }).ToList();

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, shuffled, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    [Fact]
    public async Task Duplicate_completion_is_idempotent()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);

        var first = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        var second = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal(first.Value, second.Value);
        Assert.Equal(1, _f.Storage.CompleteCalls);
    }

    [Fact]
    public async Task Concurrent_completion_completes_storage_once()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.CompleteDelay = TimeSpan.FromMilliseconds(100);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None)));

        Assert.All(results, r => Assert.True(r.IsSuccess));
        Assert.Single(results.Select(r => r.Value!.ShareToken).Distinct());
        Assert.Equal(1, _f.Storage.CompleteCalls);
    }

    [Fact]
    public async Task Complete_with_missing_part_conflicts_and_can_be_retried()
    {
        var upload = await _f.InitiateAsync(20 * MiB);
        var etag1 = _f.Storage.UploadPart(_f.Storage.SingleObjectKey(), 1, 16 * MiB);
        // The client claims part 2 although it never reached storage.
        var claimed = new List<CompletedPartRequest> { new(1, etag1), new(2, "\"forged\"") };

        var first = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, claimed, CancellationToken.None);
        Assert.Equal("parts_mismatch", first.Error?.Code);
        Assert.Equal(0, _f.Storage.CompleteCalls);

        var etag2 = _f.Storage.UploadPart(_f.Storage.SingleObjectKey(), 2, 4 * MiB);
        var retry = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, [new(1, etag1), new(2, etag2)], CancellationToken.None);
        Assert.True(retry.IsSuccess, retry.Error?.Message);
    }

    [Fact]
    public async Task Complete_rejects_etag_that_differs_from_storage()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        parts[0] = parts[0] with { ETag = "\"other\"" };

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal("parts_mismatch", result.Error?.Code);
    }

    [Theory]
    [InlineData(16 * MiB - 1, 4 * MiB)] // short non-final part
    [InlineData(16 * MiB, 4 * MiB + 1)] // final part larger than declared
    [InlineData(16 * MiB, 4 * MiB - 1)] // final part smaller than declared
    public async Task Complete_rejects_parts_with_unexpected_sizes(long part1Size, long part2Size)
    {
        var upload = await _f.InitiateAsync(20 * MiB);
        var key = _f.Storage.SingleObjectKey();
        var parts = new List<CompletedPartRequest>
        {
            new(1, _f.Storage.UploadPart(key, 1, part1Size)),
            new(2, _f.Storage.UploadPart(key, 2, part2Size)),
        };

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal("parts_mismatch", result.Error?.Code);
    }

    [Fact]
    public async Task Complete_rejects_extra_parts_in_storage()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.UploadPart(_f.Storage.SingleObjectKey(), 3, 5 * MiB);

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal("parts_mismatch", result.Error?.Code);
    }

    public static TheoryData<CompletedPartRequest[]> InvalidClaims => new()
    {
        Array.Empty<CompletedPartRequest>(),
        new[] { new CompletedPartRequest(1, "\"a\"") },
        new[] { new CompletedPartRequest(1, "\"a\""), new CompletedPartRequest(1, "\"b\"") },
        new[] { new CompletedPartRequest(1, "\"a\""), new CompletedPartRequest(3, "\"b\"") },
        new[] { new CompletedPartRequest(1, "\"a\""), new CompletedPartRequest(2, "") },
        new[] { new CompletedPartRequest(1, "\"a\""), new CompletedPartRequest(2, null) },
    };

    [Theory]
    [MemberData(nameof(InvalidClaims))]
    public async Task Complete_validates_claimed_part_list(CompletedPartRequest[] claims)
    {
        var (upload, _) = await _f.UploadAllAsync(20 * MiB);

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, claims, CancellationToken.None);

        Assert.Equal(ErrorKind.Validation, result.Error?.Kind);
    }

    [Fact]
    public async Task Expired_session_is_gone()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        _f.Time.Advance(_f.Options.SessionLifetime);

        var urls = await _f.Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest([1]), CancellationToken.None);
        var complete = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal(ErrorKind.Gone, urls.Error?.Kind);
        Assert.Equal(ErrorKind.Gone, complete.Error?.Kind);
    }

    [Fact]
    public async Task Ambiguous_completion_failure_is_resolved_by_object_state()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.ThrowAfterCompleting = true;

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    [Fact]
    public async Task Transient_completion_failure_is_retryable()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.ThrowOnComplete = true;

        var failed = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        Assert.Equal(ErrorKind.Unavailable, failed.Error?.Kind);

        _f.Storage.ThrowOnComplete = false;
        var retry = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        Assert.True(retry.IsSuccess, retry.Error?.Message);
    }

    [Fact]
    public async Task Size_mismatch_after_completion_deletes_object_and_fails_session()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.CompletedSizeDelta = 1;

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        var again = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal("size_mismatch", result.Error?.Code);
        Assert.Equal(1, _f.Storage.DeleteCalls);
        Assert.Equal("invalid_upload_state", again.Error?.Code);
    }

    [Fact]
    public async Task Upload_lost_in_storage_fails_permanently()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.DropPendingUploads();

        var result = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.Equal("upload_lost", result.Error?.Code);
    }

    [Fact]
    public async Task Abort_removes_session_and_storage_upload()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        var key = _f.Storage.SingleObjectKey();

        var abort = await _f.Uploads.AbortAsync(upload.UploadId, upload.UploadToken, CancellationToken.None);
        var complete = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        Assert.True(abort.IsSuccess);
        Assert.False(_f.Storage.HasPendingUpload(key));
        Assert.Equal(ErrorKind.NotFound, complete.Error?.Kind);
    }

    [Fact]
    public async Task Abort_after_completion_conflicts()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);

        var abort = await _f.Uploads.AbortAsync(upload.UploadId, upload.UploadToken, CancellationToken.None);

        Assert.Equal(ErrorKind.Conflict, abort.Error?.Kind);
    }

    [Fact]
    public async Task Abort_racing_completion_never_yields_both()
    {
        var (upload, parts) = await _f.UploadAllAsync(20 * MiB);
        _f.Storage.CompleteDelay = TimeSpan.FromMilliseconds(50);

        var completeTask = _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        var abortTask = _f.Uploads.AbortAsync(upload.UploadId, upload.UploadToken, CancellationToken.None);
        var complete = await completeTask;
        var abort = await abortTask;

        Assert.NotEqual(complete.IsSuccess, abort.IsSuccess);
    }

    [Fact]
    public async Task Cancelled_request_does_not_take_the_lock()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, cts.Token));

        var after = await _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, CancellationToken.None);
        Assert.True(after.IsSuccess);
    }

    [Fact]
    public async Task Client_disconnect_during_completion_still_finishes_storage_work()
    {
        var (upload, parts) = await _f.UploadAllAsync(10);
        _f.Storage.CompleteDelay = TimeSpan.FromMilliseconds(200);
        using var cts = new CancellationTokenSource();

        var task = _f.Uploads.CompleteAsync(upload.UploadId, upload.UploadToken, parts, cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();
        var result = await task;

        Assert.True(result.IsSuccess, result.Error?.Message);
    }
}
