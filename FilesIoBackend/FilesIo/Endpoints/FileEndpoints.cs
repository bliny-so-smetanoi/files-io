using FilesIo.Application.Files;
using FilesIo.Hosting;

namespace FilesIo.Endpoints;

internal static class FileEndpoints
{
    public static RouteGroupBuilder MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/files").WithTags("Files").RequireRateLimiting(RateLimitPolicies.Files);

        group.MapGet("/{shareToken}", async (string shareToken, FileShareService files, HttpContext context, CancellationToken ct) =>
                (await files.GetMetadataAsync(shareToken, ct)).ToHttp(context, value => TypedResults.Ok(value)))
            .WithName("GetFileMetadata")
            .WithSummary("Return safe metadata and expiry for a share.");

        group.MapPost("/{shareToken}/download", async (string shareToken, FileShareService files, HttpContext context, CancellationToken ct) =>
                (await files.CreateDownloadUrlAsync(shareToken, ct)).ToHttp(context, value => TypedResults.Ok(value)))
            .WithName("CreateDownloadUrl")
            .WithSummary("Issue a short-lived signed download URL.");

        return group;
    }
}
