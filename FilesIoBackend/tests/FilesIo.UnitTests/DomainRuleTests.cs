using FilesIo.Application.Options;
using FilesIo.Application.Security;
using FilesIo.Application.Uploads;

namespace FilesIo.UnitTests;

public sealed class PartPlanTests
{
    private const long MiB = UploadOptions.MiB;

    [Theory]
    [InlineData(1, 16 * MiB, 16 * MiB, 1)]
    [InlineData(16 * MiB, 16 * MiB, 16 * MiB, 1)]
    [InlineData(16 * MiB + 1, 16 * MiB, 16 * MiB, 2)]
    [InlineData(2 * UploadOptions.GiB, 16 * MiB, 16 * MiB, 128)]
    public void Uses_preferred_part_size_when_within_limits(long size, long preferred, long expectedPartSize, int expectedCount)
    {
        var plan = PartPlan.Create(size, preferred);
        Assert.Equal(expectedPartSize, plan.PartSize);
        Assert.Equal(expectedCount, plan.PartCount);
    }

    [Fact]
    public void Grows_part_size_to_respect_10000_part_limit()
    {
        var size = 200L * UploadOptions.GiB;
        var plan = PartPlan.Create(size, 5 * MiB);

        Assert.True(plan.PartCount <= UploadOptions.S3MaxParts);
        Assert.Equal(0, plan.PartSize % MiB);
        Assert.True(plan.PartSize * plan.PartCount >= size);
    }

    [Fact]
    public void Expected_sizes_sum_to_file_size_and_only_last_part_is_smaller()
    {
        var plan = PartPlan.Create(50 * MiB + 123, 16 * MiB);

        var sizes = Enumerable.Range(1, plan.PartCount).Select(plan.ExpectedPartSize).ToList();

        Assert.Equal(plan.FileSize, sizes.Sum());
        Assert.All(sizes.SkipLast(1), s => Assert.Equal(16 * MiB, s));
        Assert.Equal(2 * MiB + 123, sizes[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Expected_size_rejects_out_of_range_part_numbers(int partNumber)
    {
        var plan = PartPlan.Create(40 * MiB, 16 * MiB);
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.ExpectedPartSize(partNumber));
    }

    [Fact]
    public void Rejects_part_size_below_s3_minimum() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PartPlan.Create(10, 4 * MiB));
}

public sealed class FileNameRulesTests
{
    [Theory]
    [InlineData("report.pdf")]
    [InlineData("отчёт 2026 (final).docx")]
    [InlineData("数据.csv")]
    [InlineData(".bashrc")]
    [InlineData("emoji 😀.png")]
    public void Accepts_reasonable_names(string name) => Assert.Null(FileNameRules.ValidateFileName(name, 255));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" leading.txt")]
    [InlineData("trailing.txt ")]
    [InlineData("dir/file.txt")]
    [InlineData("dir\\file.txt")]
    [InlineData("..")]
    [InlineData("file.")]
    [InlineData("C:file")]
    [InlineData("a\u0000b")]
    [InlineData("a\nb")]
    [InlineData("a‮b.exe")] // right-to-left override spoofing
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("quote\".txt")]
    [InlineData("bad�decoding")]
    public void Rejects_unsafe_names(string? name) => Assert.NotNull(FileNameRules.ValidateFileName(name, 255));

    [Fact]
    public void Rejects_lone_surrogates() =>
        Assert.NotNull(FileNameRules.ValidateFileName("lone" + (char)0xD800 + "surrogate", 255));

    [Fact]
    public void Enforces_max_length()
    {
        Assert.Null(FileNameRules.ValidateFileName(new string('a', 10), 10));
        Assert.NotNull(FileNameRules.ValidateFileName(new string('a', 11), 10));
    }

    [Theory]
    [InlineData(null, "application/octet-stream")]
    [InlineData("", "application/octet-stream")]
    [InlineData("Application/PDF", "application/pdf")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    public void Normalizes_content_type(string? input, string expected) =>
        Assert.Equal(expected, FileNameRules.NormalizeContentType(input));

    [Theory]
    [InlineData("text")]
    [InlineData("text/html; charset=utf-8")]
    [InlineData("text/html\r\nX-Injected: 1")]
    [InlineData("*/*")]
    public void Rejects_malformed_content_type(string input) =>
        Assert.Null(FileNameRules.NormalizeContentType(input));

    [Fact]
    public void Content_disposition_is_attachment_with_ascii_fallback_and_utf8_name()
    {
        var header = FileNameRules.AttachmentContentDisposition("отчёт;100%.pdf");

        Assert.StartsWith("attachment; ", header, StringComparison.Ordinal);
        Assert.Contains("filename=\"______100_.pdf\"", header, StringComparison.Ordinal);
        Assert.Contains("filename*=UTF-8''%D0%BE%D1%82%D1%87%D1%91%D1%82%3B100%25.pdf", header, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', header);
        Assert.DoesNotContain('\n', header);
    }
}

public sealed class SecureTokensTests
{
    [Fact]
    public void Tokens_are_unique_and_well_formed()
    {
        var tokens = Enumerable.Range(0, 1000).Select(_ => SecureTokens.NewToken()).ToList();

        Assert.Equal(tokens.Count, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.All(tokens, t => Assert.True(SecureTokens.IsWellFormedToken(t)));
        Assert.All(tokens, t => Assert.Equal(SecureTokens.TokenLength, t.Length));
    }

    [Fact]
    public void Ids_are_well_formed() => Assert.True(SecureTokens.IsWellFormedId(SecureTokens.NewId()));

    [Fact]
    public void Matches_only_the_original_token()
    {
        var token = SecureTokens.NewToken();
        var hash = SecureTokens.Hash(token);

        Assert.True(SecureTokens.Matches(token, hash));
        Assert.False(SecureTokens.Matches(SecureTokens.NewToken(), hash));
        Assert.False(SecureTokens.Matches(null, hash));
        Assert.False(SecureTokens.Matches(token[..^1], hash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa+")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/")]
    public void Rejects_malformed_tokens(string? value) => Assert.False(SecureTokens.IsWellFormedToken(value));

    [Fact]
    public void Object_key_is_a_deterministic_one_way_hash()
    {
        var token = SecureTokens.NewToken();
        var key = SecureTokens.ObjectKeyForShareToken(token);

        Assert.Equal(key, SecureTokens.ObjectKeyForShareToken(token));
        Assert.Matches("^files/[0-9a-f]{64}$", key);
        Assert.DoesNotContain(token, key, StringComparison.Ordinal);
    }
}

public sealed class UploadOptionsValidatorTests
{
    private readonly UploadOptionsValidator _validator = new();

    [Fact]
    public void Defaults_are_valid() => Assert.True(_validator.Validate(null, new UploadOptions()).Succeeded);

    public static TheoryData<Action<UploadOptions>> InvalidConfigurations => new()
    {
        o => o.PartSizeBytes = 4 * UploadOptions.MiB,
        o => o.PartSizeBytes = 6 * UploadOptions.GiB,
        o => o.MaxFileSizeBytes = 0,
        o => o.MaxPartUrlsPerRequest = 0,
        o => o.PartUrlLifetime = TimeSpan.FromHours(2),
        o => o.SessionLifetime = TimeSpan.FromHours(30),
        o => o.SessionLifetime = TimeSpan.FromMinutes(5),
        o => o.FileLifetime = TimeSpan.FromDays(8),
        o => o.MaxActiveSessions = 0,
    };

    [Theory]
    [MemberData(nameof(InvalidConfigurations))]
    public void Rejects_invalid_configuration(Action<UploadOptions> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var options = new UploadOptions();
        change(options);

        Assert.True(_validator.Validate(null, options).Failed);
    }
}
