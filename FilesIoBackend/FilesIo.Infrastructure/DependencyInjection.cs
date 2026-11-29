using System.Security.Cryptography;
using FilesIo.Application.Abstractions;
using FilesIo.Infrastructure.Downloads;
using FilesIo.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FilesIo.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFilesIoInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.ServiceUrl is not null || o.PublicServiceUrl is null,
                "Storage:PublicServiceUrl is only valid together with Storage:ServiceUrl (emulators).")
            .ValidateOnStart();

        services.AddOptions<DownloadOptions>()
            .Bind(configuration.GetSection(DownloadOptions.SectionName))
            .Validate(ValidateDownloads, "Downloads: CloudFront mode requires CloudFrontDomain, CloudFrontKeyPairId and a valid RSA CloudFrontPrivateKeyPem.")
            .ValidateOnStart();

        Persistence.DatabaseSetup.AddFilesIoDatabase(services);
        services.AddSingleton<IUploadRepository, Persistence.SqliteUploadRepository>();

        services.AddSingleton<S3Clients>();
        services.AddSingleton<IObjectStorage, S3ObjectStorage>();
        services.AddSingleton<CloudFrontDownloadUrlSigner>();
        services.AddSingleton<S3PresignedDownloadUrlSigner>();
        services.AddSingleton<IDownloadUrlSigner>(sp =>
            sp.GetRequiredService<IOptions<DownloadOptions>>().Value.Mode == DownloadMode.S3Presigned
                ? sp.GetRequiredService<S3PresignedDownloadUrlSigner>()
                : sp.GetRequiredService<CloudFrontDownloadUrlSigner>());
        return services;
    }

    private static bool ValidateDownloads(DownloadOptions options)
    {
        if (options.Mode == DownloadMode.S3Presigned)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(options.CloudFrontDomain)
            || Uri.CheckHostName(options.CloudFrontDomain) != UriHostNameType.Dns
            || string.IsNullOrWhiteSpace(options.CloudFrontKeyPairId)
            || string.IsNullOrWhiteSpace(options.CloudFrontPrivateKeyPem))
        {
            return false;
        }

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(options.CloudFrontPrivateKeyPem);
            return rsa.KeySize >= 2048;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
