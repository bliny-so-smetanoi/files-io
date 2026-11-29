using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FilesIo.Application.Uploads;

namespace FilesIo.IntegrationTests;

/// <summary>Tests needing their own host (time travel, outages, limits, startup validation).</summary>
public sealed class ApiBehaviourTests
{
    private sealed record Initiated(string UploadId, string UploadToken, long PartSize, int PartCount);

    private sealed record PartUrl(int PartNumber, Uri Url);

    private sealed record Completed(string ShareToken);

    private static async Task<string> CompleteSmallUploadAsync(FilesIoApiFactory factory, HttpClient client)
    {
        var initiated = await (await client.PostAsJsonAsync("/api/uploads", new { fileName = "a.txt", size = 10 }))
            .Content.ReadFromJsonAsync<Initiated>();
        var auth = new AuthenticationHeaderValue("Bearer", initiated!.UploadToken);

        using var partsRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/uploads/{initiated.UploadId}/parts")
        {
            Content = JsonContent.Create(new { partNumbers = new[] { 1 } }),
        };
        partsRequest.Headers.Authorization = auth;
        var urls = await (await client.SendAsync(partsRequest)).Content.ReadFromJsonAsync<List<PartUrl>>();
        var etag = factory.Storage.UploadPart(urls![0].Url, 10);

        using var completeRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/uploads/{initiated.UploadId}/complete")
        {
            Content = JsonContent.Create(new[] { new { partNumber = 1, eTag = etag } }),
        };
        completeRequest.Headers.Authorization = auth;
        var completed = await (await client.SendAsync(completeRequest)).Content.ReadFromJsonAsync<Completed>();
        return completed!.ShareToken;
    }

    [Fact]
    public async Task Expired_file_returns_gone()
    {
        using var factory = new FilesIoApiFactory();
        var client = factory.CreateClient();
        var token = await CompleteSmallUploadAsync(factory, client);

        factory.Time.Advance(TimeSpan.FromHours(24));

        Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/files/{token}")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await client.PostAsync($"/api/files/{token}/download", null)).StatusCode);
    }

    [Fact]
    public async Task Completed_share_survives_api_restart()
    {
        var database = FilesIoApiFactory.NewDatabasePath();
        string token;
        using (var first = new FilesIoApiFactory(new() { ["ConnectionStrings:FilesIo"] = $"Data Source={database}" }))
        {
            token = await CompleteSmallUploadAsync(first, first.CreateClient());
        }

        // A new host process over the same SQLite file, as after a container restart.
        using var restarted = new FilesIoApiFactory(new() { ["ConnectionStrings:FilesIo"] = $"Data Source={database}" });
        var response = await restarted.CreateClient().GetAsync($"/api/files/{token}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Active_upload_survives_api_restart()
    {
        var database = FilesIoApiFactory.NewDatabasePath();
        Initiated? initiated;
        using (var first = new FilesIoApiFactory(new() { ["ConnectionStrings:FilesIo"] = $"Data Source={database}" }))
        {
            initiated = await (await first.CreateClient().PostAsJsonAsync("/api/uploads", new { fileName = "a.txt", size = 10 }))
                .Content.ReadFromJsonAsync<Initiated>();
        }

        using var restarted = new FilesIoApiFactory(new() { ["ConnectionStrings:FilesIo"] = $"Data Source={database}" });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/uploads/{initiated!.UploadId}/parts")
        {
            Content = JsonContent.Create(new { partNumbers = new[] { 1 } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", initiated.UploadToken);

        Assert.Equal(HttpStatusCode.OK, (await restarted.CreateClient().SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Initiation_is_rate_limited()
    {
        using var factory = new FilesIoApiFactory(new() { ["RateLimiting:InitiatePerMinute"] = "2" });
        var client = factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await client.PostAsJsonAsync("/api/uploads", new { fileName = "a.txt", size = 10 })).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Session_capacity_returns_service_unavailable_with_retry_after()
    {
        using var factory = new FilesIoApiFactory(new() { ["Uploads:MaxActiveSessions"] = "1" });
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/uploads", new { fileName = "a.txt", size = 10 });

        var response = await client.PostAsJsonAsync("/api/uploads", new { fileName = "b.txt", size = 10 });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task Storage_outage_is_sanitized_503_and_readiness_fails()
    {
        using var factory = new FilesIoApiFactory();
        var client = factory.CreateClient();
        factory.Storage.Unavailable = true;

        var initiate = await client.PostAsJsonAsync("/api/uploads", new { fileName = "a.txt", size = 10 });
        var body = await initiate.Content.ReadAsStringAsync();
        var ready = await client.GetAsync("/health/ready");
        var live = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, initiate.StatusCode);
        Assert.DoesNotContain("injected", body, StringComparison.Ordinal);
        Assert.DoesNotContain("filesio-test", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public void S3_presigned_downloads_are_refused_outside_development()
    {
        using var factory = new FilesIoApiFactory(new() { ["Downloads:Mode"] = "S3Presigned" });
        Assert.ThrowsAny<InvalidOperationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData("Cors:AllowedOrigins:0", "*")]
    [InlineData("Cors:AllowedOrigins:0", "https://app.test/path")]
    [InlineData("Downloads:CloudFrontPrivateKeyPem", "not a key")]
    [InlineData("Storage:BucketName", "")]
    [InlineData("Uploads:PartSizeBytes", "1024")]
    [InlineData("Shares:PublicBaseUrl", "https://app.test/f")]
    public void Invalid_configuration_fails_at_startup(string key, string value)
    {
        using var factory = new FilesIoApiFactory(new() { [key] = value });
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Part_size_is_reported_from_configuration()
    {
        using var factory = new FilesIoApiFactory(new() { ["Uploads:PartSizeBytes"] = (8 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var response = await factory.CreateClient().PostAsJsonAsync("/api/uploads", new { fileName = "a.bin", size = 20 * 1024 * 1024 });
        var initiated = await response.Content.ReadFromJsonAsync<Initiated>();

        Assert.Equal(PartPlan.Create(20 * 1024 * 1024, 8 * 1024 * 1024).PartCount, initiated!.PartCount);
        Assert.Equal(8 * 1024 * 1024, initiated.PartSize);
    }
}
