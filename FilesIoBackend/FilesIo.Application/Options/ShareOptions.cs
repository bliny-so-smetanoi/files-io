using System.ComponentModel.DataAnnotations;

namespace FilesIo.Application.Options;

public sealed class ShareOptions
{
    public const string SectionName = "Shares";

    /// <summary>Frontend URL prefix the share token is appended to, e.g. <c>https://app.example.com/s/</c>.</summary>
    [Required]
    [Url]
    public string PublicBaseUrl { get; set; } = "http://localhost:4200/f/";

    /// <summary>Lifetime of an issued download URL (never longer than the remaining file lifetime).</summary>
    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan DownloadUrlLifetime { get; set; } = TimeSpan.FromMinutes(5);
}
