using FilesIo.Application.Uploads;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FilesIo.Infrastructure.Persistence;

internal sealed class UploadSessionEntity
{
    public required string UploadId { get; set; }

    public required byte[] CapabilityHash { get; set; }

    public required string ShareToken { get; set; }

    public required string ObjectKey { get; set; }

    public required string ProviderUploadId { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public long Size { get; set; }

    public long PartSize { get; set; }

    public int PartCount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset FileExpiresAt { get; set; }

    public UploadState State { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

internal sealed class FileEntity
{
    public required string ObjectKey { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public long Size { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class FilesIoDbContext(DbContextOptions<FilesIoDbContext> options) : DbContext(options)
{
    public DbSet<UploadSessionEntity> UploadSessions => Set<UploadSessionEntity>();

    public DbSet<FileEntity> Files => Set<FileEntity>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite cannot compare DateTimeOffset natively; store UTC Unix milliseconds so range queries translate and sort correctly.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UnixMillisecondsConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UploadSessionEntity>(e =>
        {
            e.ToTable("upload_sessions");
            e.HasKey(x => x.UploadId);
            e.Property(x => x.UploadId).HasMaxLength(32);
            e.Property(x => x.CapabilityHash).HasMaxLength(32);
            e.Property(x => x.ShareToken).HasMaxLength(64);
            e.Property(x => x.ObjectKey).HasMaxLength(128);
            e.Property(x => x.ProviderUploadId).HasMaxLength(1024);
            e.Property(x => x.FileName).HasMaxLength(1024);
            e.Property(x => x.ContentType).HasMaxLength(127);
            e.Property(x => x.State).HasConversion<int>();
            e.HasIndex(x => new { x.State, x.ExpiresAt });
        });

        modelBuilder.Entity<FileEntity>(e =>
        {
            e.ToTable("files");
            e.HasKey(x => x.ObjectKey);
            e.Property(x => x.ObjectKey).HasMaxLength(128);
            e.Property(x => x.FileName).HasMaxLength(1024);
            e.Property(x => x.ContentType).HasMaxLength(127);
            e.HasIndex(x => x.ExpiresAt);
        });
    }

    private sealed class UnixMillisecondsConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.ToUnixTimeMilliseconds(),
        v => DateTimeOffset.FromUnixTimeMilliseconds(v));
}

/// <summary>Used only by <c>dotnet ef</c> to build migrations without starting the API.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<FilesIoDbContext>
{
    public FilesIoDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FilesIoDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
