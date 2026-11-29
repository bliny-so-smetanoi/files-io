using FilesIo.Application.Uploads;
using FilesIo.Hosting;

namespace FilesIo.Endpoints;

internal static class UploadEndpoints
{
    public static RouteGroupBuilder MapUploadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/uploads").WithTags("Uploads");

        group.MapPost("/", async (InitiateUploadRequest request, UploadService uploads, HttpContext context, CancellationToken ct) =>
                (await uploads.InitiateAsync(request, ct)).ToHttp(context, value => TypedResults.Ok(value)))
            .RequireRateLimiting(RateLimitPolicies.Initiate)
            .WithName("InitiateUpload")
            .WithSummary("Validate a file and start a multipart upload.");

        group.MapPost("/{id}/parts", async (string id, PartUrlsRequest request, UploadService uploads, HttpContext context, CancellationToken ct) =>
            {
                if (!BearerToken.TryRead(context.Request, out var token))
                {
                    return ResultMapping.MissingCapability();
                }

                return (await uploads.CreatePartUrlsAsync(id, token, request, ct)).ToHttp(context, value => TypedResults.Ok(value));
            })
            .RequireRateLimiting(RateLimitPolicies.Uploads)
            .WithName("CreatePartUrls")
            .WithSummary("Issue short-lived presigned URLs for the requested part numbers.");

        group.MapPost("/{id}/complete", async (string id, IReadOnlyList<CompletedPartRequest> parts, UploadService uploads, HttpContext context, CancellationToken ct) =>
            {
                if (!BearerToken.TryRead(context.Request, out var token))
                {
                    return ResultMapping.MissingCapability();
                }

                return (await uploads.CompleteAsync(id, token, parts, ct)).ToHttp(context, value => TypedResults.Ok(value));
            })
            .RequireRateLimiting(RateLimitPolicies.Uploads)
            .WithName("CompleteUpload")
            .WithSummary("Verify uploaded parts in storage and complete the upload.");

        group.MapDelete("/{id}", async (string id, UploadService uploads, HttpContext context, CancellationToken ct) =>
            {
                if (!BearerToken.TryRead(context.Request, out var token))
                {
                    return ResultMapping.MissingCapability();
                }

                return (await uploads.AbortAsync(id, token, ct)).ToHttp(context, _ => TypedResults.NoContent());
            })
            .RequireRateLimiting(RateLimitPolicies.Uploads)
            .WithName("AbortUpload")
            .WithSummary("Abort an incomplete upload.");

        return group;
    }
}
