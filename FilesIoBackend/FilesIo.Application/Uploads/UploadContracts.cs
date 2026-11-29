namespace FilesIo.Application.Uploads;

public sealed record InitiateUploadRequest(string? FileName, long Size, string? ContentType);

public sealed record InitiateUploadResponse(
    string UploadId,
    string UploadToken,
    long PartSize,
    int PartCount,
    DateTimeOffset ExpiresAt);

public sealed record PartUrlsRequest(IReadOnlyList<int>? PartNumbers);

public sealed record PartUrlResponse(int PartNumber, Uri Url, DateTimeOffset ExpiresAt);

public sealed record CompletedPartRequest(int PartNumber, string? ETag);

public sealed record CompleteUploadResponse(string ShareToken, Uri ShareUrl, DateTimeOffset ExpiresAt);
