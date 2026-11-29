using System.ComponentModel.DataAnnotations;

namespace FilesIo.Hosting;

public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Exact frontend origins, e.g. <c>https://app.example.com</c>. No wildcards.</summary>
    [Required]
    [MinLength(1)]
    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    /// <summary>IP addresses of trusted proxies (Nginx) whose X-Forwarded-* headers are honored.</summary>
    public string[] KnownProxies { get; set; } = [];

    /// <summary>CIDR networks of trusted proxies, e.g. the Docker compose network.</summary>
    public string[] KnownNetworks { get; set; } = [];
}

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 10_000)]
    public int InitiatePerMinute { get; set; } = 10;

    [Range(1, 100_000)]
    public int UploadsPerMinute { get; set; } = 240;

    [Range(1, 100_000)]
    public int FilesPerMinute { get; set; } = 60;
}

public static class RateLimitPolicies
{
    public const string Initiate = "initiate";
    public const string Uploads = "uploads";
    public const string Files = "files";
}
