using System.Security.Cryptography;
using FilesIo.Application.Abstractions;
using FilesIo.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace FilesIo.IntegrationTests;

/// <summary>
/// Runs the real API pipeline (validation, rate limiting, CORS, ProblemDetails, CloudFront signing)
/// with in-memory storage. Emulators and real AWS are covered elsewhere.
/// </summary>
public sealed class FilesIoApiFactory : WebApplicationFactory<Program>
{
    public const string FrontendOrigin = "https://app.test";
    public const string DownloadDomain = "files.test";
    public const string KeyPairId = "K2TESTKEYPAIRID";

    private readonly Dictionary<string, string?> _overrides;

    public FilesIoApiFactory()
        : this(new Dictionary<string, string?>())
    {
    }

    internal FilesIoApiFactory(Dictionary<string, string?> overrides)
    {
        _overrides = overrides;
        SigningKey = RSA.Create(2048);
    }

    /// <summary>Unique SQLite file under the temp directory (left for the OS temp cleanup).</summary>
    public static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "filesio-tests", Guid.NewGuid().ToString("N") + ".db");

    public FakeObjectStorage Storage { get; } = new();

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public RSA SigningKey { get; }

    public string EnvironmentName { get; init; } = "Testing";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment(EnvironmentName);
        builder.ConfigureAppConfiguration(config =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:FilesIo"] = $"Data Source={NewDatabasePath()}",
                ["Storage:BucketName"] = "filesio-test",
                ["Shares:PublicBaseUrl"] = FrontendOrigin + "/f/",
                ["Cors:AllowedOrigins:0"] = FrontendOrigin,
                ["Downloads:Mode"] = "CloudFront",
                ["Downloads:CloudFrontDomain"] = DownloadDomain,
                ["Downloads:CloudFrontKeyPairId"] = KeyPairId,
                ["Downloads:CloudFrontPrivateKeyPem"] = SigningKey.ExportRSAPrivateKeyPem(),
                ["RateLimiting:InitiatePerMinute"] = "1000",
                ["RateLimiting:UploadsPerMinute"] = "1000",
                ["RateLimiting:FilesPerMinute"] = "1000",
            };
            foreach (var (key, value) in _overrides)
            {
                settings[key] = value;
            }

            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(Storage);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SigningKey.Dispose();
        }

        base.Dispose(disposing);
    }
}
