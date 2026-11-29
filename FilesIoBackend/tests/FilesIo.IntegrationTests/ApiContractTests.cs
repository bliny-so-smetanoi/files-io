using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FilesIo.Application.Uploads;

namespace FilesIo.IntegrationTests;

public sealed class ApiContractTests : IClassFixture<FilesIoApiFactory>
{
    private const long MiB = 1024 * 1024;
    private readonly FilesIoApiFactory _factory;
    private readonly HttpClient _client;

    public ApiContractTests(FilesIoApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed record Initiated(string UploadId, string UploadToken, long PartSize, int PartCount, DateTimeOffset ExpiresAt);

    private sealed record PartUrl(int PartNumber, Uri Url, DateTimeOffset ExpiresAt);

    private sealed record Completed(string ShareToken, Uri ShareUrl, DateTimeOffset ExpiresAt);

    private sealed record Metadata(string FileName, long Size, string ContentType, DateTimeOffset ExpiresAt);

    private sealed record Download(Uri Url, DateTimeOffset ExpiresAt);

    private async Task<Initiated> InitiateAsync(long size, string fileName = "report.pdf")
    {
        var response = await _client.PostAsJsonAsync("/api/uploads", new { fileName, size, contentType = "application/pdf" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Initiated>())!;
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    private async Task<(Initiated Upload, List<object> Parts)> UploadAllAsync(long size)
    {
        var upload = await InitiateAsync(size);
        var numbers = Enumerable.Range(1, upload.PartCount).ToArray();
        var response = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/parts", upload.UploadToken, new { partNumbers = numbers }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var urls = (await response.Content.ReadFromJsonAsync<List<PartUrl>>())!;

        var plan = PartPlan.Create(size, upload.PartSize);
        var parts = urls
            .Select(u => (object)new { partNumber = u.PartNumber, eTag = _factory.Storage.UploadPart(u.Url, plan.ExpectedPartSize(u.PartNumber)) })
            .ToList();
        return (upload, parts);
    }

    private async Task<Completed> CompleteAsync(long size)
    {
        var (upload, parts) = await UploadAllAsync(size);
        var response = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/complete", upload.UploadToken, parts));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Completed>())!;
    }

    [Fact]
    public async Task Full_upload_and_download_flow()
    {
        var completed = await CompleteAsync(40 * MiB);
        Assert.Equal(new Uri(FilesIoApiFactory.FrontendOrigin + "/f/" + completed.ShareToken), completed.ShareUrl);

        var metadata = await _client.GetFromJsonAsync<Metadata>($"/api/files/{completed.ShareToken}");
        Assert.Equal(new Metadata("report.pdf", 40 * MiB, "application/pdf", completed.ExpiresAt), metadata);

        var response = await _client.PostAsync($"/api/files/{completed.ShareToken}/download", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var download = (await response.Content.ReadFromJsonAsync<Download>())!;
        Assert.Equal(FilesIoApiFactory.DownloadDomain, download.Url.Host);
        Assert.Equal(Uri.UriSchemeHttps, download.Url.Scheme);
        AssertValidCloudFrontSignature(download.Url, download.ExpiresAt);
    }

    /// <summary>Verifies the canned-policy signature with the public key, as CloudFront would.</summary>
    private void AssertValidCloudFrontSignature(Uri url, DateTimeOffset expiresAt)
    {
        var query = url.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        Assert.Equal(FilesIoApiFactory.KeyPairId, query["Key-Pair-Id"]);
        Assert.Equal(expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), query["Expires"]);

        var resource = url.GetLeftPart(UriPartial.Path);
        var policy = $"{{\"Statement\":[{{\"Resource\":\"{resource}\",\"Condition\":{{\"DateLessThan\":{{\"AWS:EpochTime\":{query["Expires"]}}}}}}}]}}";
        var signature = Convert.FromBase64String(query["Signature"].Replace('-', '+').Replace('_', '=').Replace('~', '/'));
        using var publicKey = RSA.Create();
        publicKey.ImportRSAPublicKey(_factory.SigningKey.ExportRSAPublicKey(), out _);
        Assert.True(publicKey.VerifyData(Encoding.UTF8.GetBytes(policy), signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public async Task Invalid_initiation_returns_validation_problem()
    {
        var response = await _client.PostAsJsonAsync("/api/uploads", new { fileName = "../x", size = 0, contentType = "bad" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = problem.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("fileName", out _));
        Assert.True(errors.TryGetProperty("size", out _));
        Assert.True(errors.TryGetProperty("contentType", out _));
        Assert.Equal("validation_failed", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Too_large_file_is_rejected()
    {
        var response = await _client.PostAsJsonAsync("/api/uploads", new { fileName = "big.iso", size = (40 * MiB) + 1 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Malformed_json_is_bad_request()
    {
        var response = await _client.PostAsync("/api/uploads", new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Mutations_without_bearer_token_are_unauthorized()
    {
        var upload = await InitiateAsync(10);

        var response = await _client.PostAsJsonAsync($"/api/uploads/{upload.UploadId}/parts", new { partNumbers = new[] { 1 } });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_capability_is_not_found()
    {
        var upload = await InitiateAsync(10);

        var response = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/parts",
            Application.Security.SecureTokens.NewToken(), new { partNumbers = new[] { 1 } }));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Incomplete_parts_conflict()
    {
        var upload = await InitiateAsync(20 * MiB);

        var response = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/complete", upload.UploadToken,
            new[] { new { partNumber = 1, eTag = "\"a\"" }, new { partNumber = 2, eTag = "\"b\"" } }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_completion_returns_same_share()
    {
        var (upload, parts) = await UploadAllAsync(10);
        var first = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/complete", upload.UploadToken, parts));
        var second = await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/complete", upload.UploadToken, parts));

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await first.Content.ReadFromJsonAsync<Completed>())!.ShareToken, (await second.Content.ReadFromJsonAsync<Completed>())!.ShareToken);
    }

    [Fact]
    public async Task Abort_returns_no_content_and_abort_after_complete_conflicts()
    {
        var pending = await InitiateAsync(10);
        var abort = await _client.SendAsync(Authorized(HttpMethod.Delete, $"/api/uploads/{pending.UploadId}", pending.UploadToken));
        Assert.Equal(HttpStatusCode.NoContent, abort.StatusCode);

        var (upload, parts) = await UploadAllAsync(10);
        await _client.SendAsync(Authorized(HttpMethod.Post, $"/api/uploads/{upload.UploadId}/complete", upload.UploadToken, parts));
        var late = await _client.SendAsync(Authorized(HttpMethod.Delete, $"/api/uploads/{upload.UploadId}", upload.UploadToken));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [Fact]
    public async Task Unknown_share_is_not_found_and_problem_does_not_echo_the_token()
    {
        var token = Application.Security.SecureTokens.NewToken();

        var response = await _client.GetAsync($"/api/files/{token}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        Assert.Contains("file_not_found", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Responses_are_not_cacheable_and_carry_correlation_id()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-ID", "abc-123");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("abc-123", response.Headers.GetValues("X-Correlation-ID").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Oversized_control_request_is_rejected()
    {
        var huge = new string('a', 100 * 1024);
        var response = await _client.PostAsync("/api/uploads",
            new StringContent($"{{\"fileName\":\"{huge}\",\"size\":1}}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Cors_allows_only_the_configured_origin()
    {
        async Task<HttpResponseMessage> Preflight(string origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Options, "/api/uploads");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
            return await _client.SendAsync(request);
        }

        var allowed = await Preflight(FilesIoApiFactory.FrontendOrigin);
        var denied = await Preflight("https://evil.test");

        Assert.Equal(FilesIoApiFactory.FrontendOrigin, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task OpenApi_is_not_exposed_outside_development()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
