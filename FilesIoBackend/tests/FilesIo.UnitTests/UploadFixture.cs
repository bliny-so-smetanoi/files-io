using FilesIo.Application.Abstractions;
using FilesIo.Application.Files;
using FilesIo.Application.Options;
using FilesIo.Application.Uploads;
using FilesIo.Infrastructure.Persistence;
using FilesIo.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace FilesIo.UnitTests;

/// <summary>Application services wired to a real, migrated SQLite database file and in-memory storage.</summary>
internal sealed class UploadFixture : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), "filesio-tests", Guid.NewGuid().ToString("N") + ".db");
    private readonly ServiceProvider _services;
    private readonly List<UploadService> _created = [];

    public UploadFixture(Action<UploadOptions>? configure = null)
    {
        configure?.Invoke(Options);
        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:FilesIo"] = $"Data Source={_databasePath}" })
            .Build());
        DatabaseSetup.AddFilesIoDatabase(collection);
        _services = collection.BuildServiceProvider();
        _services.MigrateFilesIoDatabaseAsync().GetAwaiter().GetResult();
        Repository = new SqliteUploadRepository(_services.GetRequiredService<IDbContextFactory<FilesIoDbContext>>());
        Uploads = CreateUploadService();
        Shares = CreateShareService();
        Cleanup = new ExpiredDataCleanup(Repository, Storage, Time, MsOptions.Create(Options), NullLogger<ExpiredDataCleanup>.Instance);
    }

    public FakeTimeProvider Time { get; } = new(Start);

    public FakeObjectStorage Storage { get; } = new();

    public UploadOptions Options { get; } = new();

    public ShareOptions ShareOptions { get; } = new() { PublicBaseUrl = "https://app.test/f/" };

    public IUploadRepository Repository { get; }

    public UploadService Uploads { get; }

    public FileShareService Shares { get; }

    public ExpiredDataCleanup Cleanup { get; }

    /// <summary>A fresh service instance over the same database, as after an API restart.</summary>
    public UploadService CreateUploadService()
    {
        var service = new UploadService(Storage, Repository, Time, MsOptions.Create(Options), MsOptions.Create(ShareOptions), NullLogger<UploadService>.Instance);
        _created.Add(service);
        return service;
    }

    public FileShareService CreateShareService() =>
        new(Repository, new FakeDownloadUrlSigner(), Time, MsOptions.Create(ShareOptions), NullLogger<FileShareService>.Instance);

    public async Task<InitiateUploadResponse> InitiateAsync(long size, string fileName = "report.pdf")
    {
        var result = await Uploads.InitiateAsync(new InitiateUploadRequest(fileName, size, "application/pdf"), CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    /// <summary>Initiates, fetches part URLs and simulates the browser uploading every part with the correct sizes.</summary>
    public async Task<(InitiateUploadResponse Upload, List<CompletedPartRequest> Parts)> UploadAllAsync(long size)
    {
        var upload = await InitiateAsync(size);
        var plan = PartPlan.Create(size, upload.PartSize);
        var parts = new List<CompletedPartRequest>();
        foreach (var batch in Enumerable.Range(1, upload.PartCount).Chunk(Options.MaxPartUrlsPerRequest))
        {
            var urls = await Uploads.CreatePartUrlsAsync(upload.UploadId, upload.UploadToken, new PartUrlsRequest(batch), CancellationToken.None);
            Assert.True(urls.IsSuccess, urls.Error?.Message);
            foreach (var url in urls.Value!)
            {
                var etag = Storage.UploadPart(url.Url, plan.ExpectedPartSize(url.PartNumber));
                parts.Add(new CompletedPartRequest(url.PartNumber, etag));
            }
        }

        return (upload, parts);
    }

    public void Dispose()
    {
        _created.ForEach(s => s.Dispose());
        _services.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            try
            {
                File.Delete(_databasePath + suffix);
            }
            catch (IOException)
            {
                // Best effort; temp directory.
            }
        }
    }
}
