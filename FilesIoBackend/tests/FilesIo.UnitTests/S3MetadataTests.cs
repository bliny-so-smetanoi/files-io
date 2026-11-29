using Amazon.S3.Model;
using FilesIo.Infrastructure.Storage;

namespace FilesIo.UnitTests;

public sealed class S3MetadataTests
{
    [Fact]
    public void Parses_metadata_written_by_filesio()
    {
        var metadata = new MetadataCollection();
        metadata.Add(S3ObjectStorage.MetaFileName, Uri.EscapeDataString("отчёт 2026.pdf"));
        metadata.Add(S3ObjectStorage.MetaContentType, "application/pdf");
        metadata.Add(S3ObjectStorage.MetaSize, "1234");
        metadata.Add(S3ObjectStorage.MetaExpiresAt, "2026-01-02T12:00:00.0000000Z");

        var parsed = S3ObjectStorage.ParseMetadata(metadata);

        Assert.NotNull(parsed);
        Assert.Equal("отчёт 2026.pdf", parsed.FileName);
        Assert.Equal(1234, parsed.Size);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero), parsed.ExpiresAt);
    }

    [Theory]
    [InlineData(null, "1", "2026-01-02T12:00:00Z")]
    [InlineData("a", "-1", "2026-01-02T12:00:00Z")]
    [InlineData("a", "abc", "2026-01-02T12:00:00Z")]
    [InlineData("a", "1", "tomorrow")]
    public void Rejects_incomplete_or_malformed_metadata(string? fileName, string size, string expiresAt)
    {
        var metadata = new MetadataCollection();
        if (fileName is not null)
        {
            metadata.Add(S3ObjectStorage.MetaFileName, fileName);
        }

        metadata.Add(S3ObjectStorage.MetaContentType, "text/plain");
        metadata.Add(S3ObjectStorage.MetaSize, size);
        metadata.Add(S3ObjectStorage.MetaExpiresAt, expiresAt);

        Assert.Null(S3ObjectStorage.ParseMetadata(metadata));
    }
}
