using Microsoft.Extensions.Options;

namespace FilesIo.Application.Options;

public sealed class UploadOptions
{
    public const string SectionName = "Uploads";

    public const long MiB = 1024L * 1024L;
    public const long GiB = 1024L * MiB;

    /// <summary>S3 multipart limits.</summary>
    public const long S3MinPartSize = 5 * MiB;
    public const long S3MaxPartSize = 5 * GiB;
    public const int S3MaxParts = 10_000;
    public const long S3MaxObjectSize = 5 * 1024L * GiB;

    /// <summary>Largest accepted file. Default 40 MiB.</summary>
    public long MaxFileSizeBytes { get; set; } = 40 * MiB;

    /// <summary>Preferred part size. Increased automatically when the file would need more than 10,000 parts. Default 16 MiB.</summary>
    public long PartSizeBytes { get; set; } = 16 * MiB;

    /// <summary>Maximum part URLs issued in one request.</summary>
    public int MaxPartUrlsPerRequest { get; set; } = 100;

    /// <summary>Lifetime of a presigned part URL. Default 15 minutes.</summary>
    public TimeSpan PartUrlLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long an active (incomplete) upload session is accepted. Default 6 hours.</summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(6);

    /// <summary>How long a completed session is kept to answer duplicate completion calls.</summary>
    public TimeSpan CompletedSessionRetention { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Upper bound on concurrently tracked sessions (memory bound).</summary>
    public int MaxActiveSessions { get; set; } = 200;

    /// <summary>Logical file lifetime measured from upload initiation. Default 24 hours.</summary>
    public TimeSpan FileLifetime { get; set; } = TimeSpan.FromHours(24);

    public int MaxFileNameLength { get; set; } = 255;

    /// <summary>How often expired sessions and stale file records are removed.</summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>File records are kept this long after expiry so the API answers 410 rather than 404.</summary>
    public TimeSpan ExpiredFileRecordRetention { get; set; } = TimeSpan.FromDays(2);
}

public sealed class UploadOptionsValidator : IValidateOptions<UploadOptions>
{
    public ValidateOptionsResult Validate(string? name, UploadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.MaxFileSizeBytes <= 0 || options.MaxFileSizeBytes > UploadOptions.S3MaxObjectSize)
        {
            failures.Add($"{nameof(options.MaxFileSizeBytes)} must be between 1 and 5 TiB.");
        }

        if (options.PartSizeBytes < UploadOptions.S3MinPartSize || options.PartSizeBytes > UploadOptions.S3MaxPartSize)
        {
            failures.Add($"{nameof(options.PartSizeBytes)} must be between 5 MiB and 5 GiB.");
        }

        if (options.MaxPartUrlsPerRequest is < 1 or > 1000)
        {
            failures.Add($"{nameof(options.MaxPartUrlsPerRequest)} must be between 1 and 1000.");
        }

        if (options.PartUrlLifetime < TimeSpan.FromMinutes(1) || options.PartUrlLifetime > TimeSpan.FromHours(1))
        {
            failures.Add($"{nameof(options.PartUrlLifetime)} must be between 1 minute and 1 hour.");
        }

        if (options.FileLifetime <= TimeSpan.Zero || options.FileLifetime > TimeSpan.FromDays(7))
        {
            failures.Add($"{nameof(options.FileLifetime)} must be positive and at most 7 days.");
        }

        if (options.SessionLifetime < options.PartUrlLifetime || options.SessionLifetime >= options.FileLifetime)
        {
            failures.Add($"{nameof(options.SessionLifetime)} must be at least {nameof(options.PartUrlLifetime)} and shorter than {nameof(options.FileLifetime)}.");
        }

        if (options.CompletedSessionRetention < TimeSpan.Zero || options.CompletedSessionRetention > TimeSpan.FromHours(1))
        {
            failures.Add($"{nameof(options.CompletedSessionRetention)} must be between 0 and 1 hour.");
        }

        if (options.MaxActiveSessions is < 1 or > 100_000)
        {
            failures.Add($"{nameof(options.MaxActiveSessions)} must be between 1 and 100000.");
        }

        if (options.MaxFileNameLength is < 1 or > 1024)
        {
            failures.Add($"{nameof(options.MaxFileNameLength)} must be between 1 and 1024.");
        }

        if (options.CleanupInterval < TimeSpan.FromSeconds(10) || options.CleanupInterval > TimeSpan.FromDays(1))
        {
            failures.Add($"{nameof(options.CleanupInterval)} must be between 10 seconds and 1 day.");
        }

        if (options.ExpiredFileRecordRetention < TimeSpan.Zero || options.ExpiredFileRecordRetention > TimeSpan.FromDays(30))
        {
            failures.Add($"{nameof(options.ExpiredFileRecordRetention)} must be between 0 and 30 days.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
