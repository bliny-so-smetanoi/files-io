using FilesIo.Application.Options;

namespace FilesIo.Application.Uploads;

/// <summary>Part layout for a multipart upload, respecting S3 limits (≤10,000 parts, ≥5 MiB except the last).</summary>
public sealed record PartPlan(long FileSize, long PartSize, int PartCount)
{
    public static PartPlan Create(long fileSize, long preferredPartSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(preferredPartSize, UploadOptions.S3MinPartSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fileSize, UploadOptions.S3MaxObjectSize);

        var partSize = Math.Min(preferredPartSize, UploadOptions.S3MaxPartSize);
        var minimumForPartLimit = CeilDiv(fileSize, UploadOptions.S3MaxParts);
        if (minimumForPartLimit > partSize)
        {
            // Round up to a whole MiB to keep parts aligned and readable.
            partSize = CeilDiv(minimumForPartLimit, UploadOptions.MiB) * UploadOptions.MiB;
        }

        var partCount = (int)CeilDiv(fileSize, partSize);
        return new PartPlan(fileSize, partSize, partCount);
    }

    /// <summary>Exact byte size storage must report for <paramref name="partNumber"/> (1-based).</summary>
    public long ExpectedPartSize(int partNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(partNumber, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partNumber, PartCount);
        return partNumber < PartCount ? PartSize : FileSize - (PartSize * (PartCount - 1));
    }

    private static long CeilDiv(long value, long divisor) => (value + divisor - 1) / divisor;
}
