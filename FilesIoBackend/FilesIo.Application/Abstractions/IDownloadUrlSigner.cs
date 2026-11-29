namespace FilesIo.Application.Abstractions;

/// <summary>Issues short-lived download URLs (CloudFront signed URL in AWS, S3 presigned GET for local development).</summary>
public interface IDownloadUrlSigner
{
    Task<Uri> CreateDownloadUrlAsync(string objectKey, DateTimeOffset expiresAt, CancellationToken cancellationToken);
}
