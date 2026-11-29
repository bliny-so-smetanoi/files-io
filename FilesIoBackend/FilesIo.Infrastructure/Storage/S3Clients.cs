using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Options;

namespace FilesIo.Infrastructure.Storage;

/// <summary>
/// S3 clients. <see cref="Presigner"/> differs from <see cref="Api"/> only when an emulator is reached by the
/// browser under another host name than by the API container (e.g. <c>localhost:7070</c> vs <c>s3:7070</c>).
/// </summary>
internal sealed class S3Clients : IDisposable
{
    public S3Clients(IOptions<StorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var o = options.Value;
        Api = new AmazonS3Client(CreateConfig(o, o.ServiceUrl));
        Presigner = o.PublicServiceUrl is null || o.PublicServiceUrl == o.ServiceUrl
            ? Api
            : new AmazonS3Client(CreateConfig(o, o.PublicServiceUrl));
    }

    public IAmazonS3 Api { get; }

    public IAmazonS3 Presigner { get; }

    public void Dispose()
    {
        if (!ReferenceEquals(Presigner, Api))
        {
            Presigner.Dispose();
        }

        Api.Dispose();
    }

    private static AmazonS3Config CreateConfig(StorageOptions options, Uri? serviceUrl)
    {
        var config = new AmazonS3Config
        {
            // Only send/validate checksums when an operation requires them: browser part uploads carry none.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            ForcePathStyle = options.ForcePathStyle,
            Timeout = TimeSpan.FromSeconds(30),
            MaxErrorRetry = 3,
        };

        if (serviceUrl is null)
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }
        else
        {
            config.ServiceURL = serviceUrl.ToString();
            config.AuthenticationRegion = options.Region;
        }

        return config;
    }
}
