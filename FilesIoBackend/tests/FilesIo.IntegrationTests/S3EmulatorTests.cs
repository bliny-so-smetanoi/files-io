using System.Net;
using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using FilesIo.Application.Abstractions;
using FilesIo.Application.Files;
using FilesIo.Application.Options;
using FilesIo.Application.Uploads;
using FilesIo.Infrastructure.Downloads;
using FilesIo.Infrastructure.Storage;
using FilesIo.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace FilesIo.IntegrationTests;

/// <summary>Runs only when FILESIO_S3_EMULATOR_TESTS=1 (requires Docker). Reported as skipped otherwise.</summary>
public sealed class EmulatorFactAttribute : FactAttribute
{
    public EmulatorFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FILESIO_S3_EMULATOR_TESTS") != "1")
        {
            Skip = "Set FILESIO_S3_EMULATOR_TESTS=1 with Docker running to execute S3 emulator tests.";
        }
    }
}

/// <summary>
/// Real S3 adapter + upload algorithm against an S3 emulator (Versity S3 Gateway, which verifies SigV4 signatures): presigned multipart PUTs, ETags, ListParts, completion,
/// metadata round trip, presigned download and abort. Does not prove IAM, CORS, CloudFront or AWS signing behavior.
/// </summary>
#pragma warning disable CA1001 // disposed in IAsyncLifetime.DisposeAsync
public sealed class S3EmulatorTests : IAsyncLifetime
#pragma warning restore CA1001
{
    // MinIO no longer publishes public container images; Versity S3 Gateway (Apache-2.0) is used instead.
    // Pinned for reproducibility.
    private const string EmulatorImage = "versity/versitygw:v1.11.0";
    private const int EmulatorPort = 7070;
    private const string AccessKey = "filesio-test";
    private const string SecretKey = "filesio-test-secret";
    private const string Bucket = "filesio-emulator";
    private const long MiB = UploadOptions.MiB;

    private IContainer? _emulator;
    private S3Clients? _clients;
    private IOptions<StorageOptions>? _storageOptions;

    private sealed class IOptions<T>(T value) : Microsoft.Extensions.Options.IOptions<T>
        where T : class
    {
        public T Value { get; } = value;
    }

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("FILESIO_S3_EMULATOR_TESTS") != "1")
        {
            return;
        }

        _emulator = new ContainerBuilder(EmulatorImage)
            .WithEnvironment("ROOT_ACCESS_KEY_ID", AccessKey)
            .WithEnvironment("ROOT_SECRET_ACCESS_KEY", SecretKey)
            .WithEnvironment("VGW_REGION", "eu-central-1")
            .WithCommand("--health", "/health", "posix", "/tmp")
            .WithPortBinding(EmulatorPort, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/health").ForPort(EmulatorPort)))
            .Build();
        await _emulator.StartAsync();

        // The default AWS credential chain reads these, exactly like the API does in local development.
        Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", AccessKey);
        Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", SecretKey);

        _storageOptions = new IOptions<StorageOptions>(new StorageOptions
        {
            BucketName = Bucket,
            Region = "eu-central-1",
            ServiceUrl = new Uri($"http://{_emulator.Hostname}:{_emulator.GetMappedPublicPort(EmulatorPort)}"),
            ForcePathStyle = true,
        });
        _clients = new S3Clients(_storageOptions);
        await _clients.Api.PutBucketAsync(new PutBucketRequest
        {
            BucketName = Bucket,
            BucketRegion = S3Region.EUCentral1, // like real S3, a regional endpoint requires a matching location constraint
        });
    }

    public async Task DisposeAsync()
    {
        _clients?.Dispose();
        if (_emulator is not null)
        {
            await _emulator.DisposeAsync();
        }
    }

    [EmulatorFact]
    public async Task Multipart_upload_through_presigned_urls_round_trips_bytes()
    {
        var storage = new S3ObjectStorage(_clients!, _storageOptions!);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:FilesIo"] = $"Data Source={FilesIoApiFactory.NewDatabasePath()}",
        }).Build());
        DatabaseSetup.AddFilesIoDatabase(services);
        await using var provider = services.BuildServiceProvider();
        await provider.MigrateFilesIoDatabaseAsync();
        var repository = new SqliteUploadRepository(provider.GetRequiredService<IDbContextFactory<FilesIoDbContext>>());

        var uploadOptions = MsOptions.Create(new UploadOptions { PartSizeBytes = 5 * MiB });
        var shareOptions = MsOptions.Create(new ShareOptions { PublicBaseUrl = "http://localhost:4200/f/" });
        using var uploads = new UploadService(storage, repository, TimeProvider.System, uploadOptions, shareOptions, NullLogger<UploadService>.Instance);

        var content = RandomNumberGenerator.GetBytes((int)(11 * MiB) + 3);
        var initiated = (await uploads.InitiateAsync(new InitiateUploadRequest("данные test.bin", content.Length, "application/x-test"), CancellationToken.None)).Value!;
        Assert.Equal(3, initiated.PartCount);

        var urls = (await uploads.CreatePartUrlsAsync(initiated.UploadId, initiated.UploadToken, new PartUrlsRequest([1, 2, 3]), CancellationToken.None)).Value!;
        using var http = new HttpClient();
        var completed = new List<CompletedPartRequest>();
        foreach (var url in urls)
        {
            var offset = (int)((url.PartNumber - 1) * initiated.PartSize);
            var length = (int)Math.Min(initiated.PartSize, content.Length - offset);
            using var body = new ByteArrayContent(content, offset, length);
            var put = await http.PutAsync(url.Url, body);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            completed.Add(new CompletedPartRequest(url.PartNumber, put.Headers.ETag!.Tag));
        }

        var result = await uploads.CompleteAsync(initiated.UploadId, initiated.UploadToken, completed, CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);

        var shares = new FileShareService(repository, new S3PresignedDownloadUrlSigner(_clients!, _storageOptions!), TimeProvider.System,
            shareOptions, NullLogger<FileShareService>.Instance);
        var metadata = (await shares.GetMetadataAsync(result.Value!.ShareToken, CancellationToken.None)).Value!;
        Assert.Equal("данные test.bin", metadata.FileName);
        Assert.Equal(content.Length, metadata.Size);

        var download = (await shares.CreateDownloadUrlAsync(result.Value.ShareToken, CancellationToken.None)).Value!;
        var response = await http.GetAsync(download.Url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SHA256.HashData(content), SHA256.HashData(await response.Content.ReadAsByteArrayAsync()));
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);

        // Unsigned direct access to the private bucket is denied.
        var direct = await http.GetAsync(new Uri(_storageOptions!.Value.ServiceUrl!, $"{Bucket}/{Application.Security.SecureTokens.ObjectKeyForShareToken(result.Value.ShareToken)}"));
        Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
    }

    [EmulatorFact]
    public async Task Aborted_upload_is_gone_from_storage()
    {
        var storage = new S3ObjectStorage(_clients!, _storageOptions!);
        var key = "files/abort-test";
        var id = await storage.CreateMultipartUploadAsync(key, new StoredObjectMetadata("a.bin", "application/octet-stream", 1, DateTimeOffset.UtcNow.AddDays(1)), CancellationToken.None);

        await storage.AbortMultipartUploadAsync(key, id, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<ObjectStorageException>(() => storage.ListPartsAsync(key, id, CancellationToken.None));
        Assert.Equal(ObjectStorageErrorKind.NotFound, ex.Kind);
        Assert.Null(await storage.HeadObjectAsync(key, CancellationToken.None));
        Assert.True(await storage.IsAvailableAsync(CancellationToken.None));
    }

    [EmulatorFact]
    public async Task Readiness_reports_missing_bucket()
    {
        var options = new IOptions<StorageOptions>(new StorageOptions
        {
            BucketName = "does-not-exist",
            ServiceUrl = _storageOptions!.Value.ServiceUrl,
            ForcePathStyle = true,
        });
        using var clients = new S3Clients(options);

        Assert.False(await new S3ObjectStorage(clients, options).IsAvailableAsync(CancellationToken.None));
        _ = typeof(AmazonS3Client);
    }
}
