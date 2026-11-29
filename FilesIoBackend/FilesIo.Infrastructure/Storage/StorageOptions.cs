using System.ComponentModel.DataAnnotations;

namespace FilesIo.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Private bucket for user files.</summary>
    [Required]
    [MinLength(3)]
    public string BucketName { get; set; } = string.Empty;

    [Required]
    public string Region { get; set; } = "eu-central-1";

    /// <summary>Optional S3-compatible endpoint (local emulator only). Leave empty for AWS.</summary>
    public Uri? ServiceUrl { get; set; }

    /// <summary>Path-style addressing, required by most emulators.</summary>
    public bool ForcePathStyle { get; set; }

    /// <summary>Optional public endpoint used in presigned URLs when the browser reaches the emulator via another host name.</summary>
    public Uri? PublicServiceUrl { get; set; }
}

public enum DownloadMode
{
    /// <summary>CloudFront signed URLs with a trusted key group (AWS environments).</summary>
    CloudFront,

    /// <summary>S3 presigned GET. Explicit opt-in for local development only.</summary>
    S3Presigned,
}

public sealed class DownloadOptions
{
    public const string SectionName = "Downloads";

    public DownloadMode Mode { get; set; } = DownloadMode.CloudFront;

    /// <summary>Download distribution host name, e.g. <c>files.example.com</c>.</summary>
    public string? CloudFrontDomain { get; set; }

    /// <summary>CloudFront public key ID belonging to the distribution's trusted key group.</summary>
    public string? CloudFrontKeyPairId { get; set; }

    /// <summary>
    /// PEM-encoded RSA private key. Provisioned out of band (SSM SecureString → environment), never via Terraform.
    /// </summary>
    public string? CloudFrontPrivateKeyPem { get; set; }

    /// <summary>Secrets Manager secret ID/ARN; when set, the PEM is loaded from it at startup.</summary>
    public string? CloudFrontPrivateKeySecretId { get; set; }
}
