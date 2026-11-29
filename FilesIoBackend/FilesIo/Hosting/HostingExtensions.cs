using System.Net;
using System.Threading.RateLimiting;
using FilesIo.Infrastructure.Storage;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FilesIo.Hosting;

internal static class HostingExtensions
{
    public static IServiceCollection AddFilesIoHosting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CorsOptions>()
            .Bind(configuration.GetSection(CorsOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.AllowedOrigins.All(IsExactOrigin), "Cors:AllowedOrigins must be exact origins (scheme://host[:port]) without wildcards or paths.")
            .ValidateOnStart();

        services.AddOptions<RateLimitingOptions>()
            .Bind(configuration.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ReverseProxyOptions>()
            .Bind(configuration.GetSection(ReverseProxyOptions.SectionName));

        services.AddCors();
        services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
            .Configure<IOptions<CorsOptions>>((cors, origins) => cors.AddDefaultPolicy(policy => policy
                .WithOrigins(origins.Value.AllowedOrigins)
                .WithMethods(HttpMethods.Get, HttpMethods.Post, HttpMethods.Delete)
                .WithHeaders("Authorization", "Content-Type", RequestPipelineMiddleware.CorrelationHeader)
                .WithExposedHeaders(RequestPipelineMiddleware.CorrelationHeader)
                .SetPreflightMaxAge(TimeSpan.FromHours(1))));

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ReverseProxyOptions>>((forwarded, proxy) =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.ForwardLimit = 1;
                foreach (var address in proxy.Value.KnownProxies)
                {
                    forwarded.KnownProxies.Add(IPAddress.Parse(address));
                }

                foreach (var network in proxy.Value.KnownNetworks)
                {
                    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
                }
            });

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<RateLimitingOptions>>((limiter, limits) =>
            {
                var l = limits.Value;
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.AddPolicy(RateLimitPolicies.Initiate, ctx => PerClient(ctx, l.InitiatePerMinute));
                limiter.AddPolicy(RateLimitPolicies.Uploads, ctx => PerClient(ctx, l.UploadsPerMinute));
                limiter.AddPolicy(RateLimitPolicies.Files, ctx => PerClient(ctx, l.FilesPerMinute));
                limiter.OnRejected = async (rejected, ct) =>
                {
                    var http = rejected.HttpContext;
                    http.Response.Headers.RetryAfter = "60";
                    var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
                    await problems.WriteAsync(new ProblemDetailsContext
                    {
                        HttpContext = http,
                        ProblemDetails =
                        {
                            Status = StatusCodes.Status429TooManyRequests,
                            Title = "Too many requests. Retry later.",
                            Extensions = { ["code"] = "rate_limited" },
                        },
                    }).ConfigureAwait(false);
                };
            });

        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
        {
            ctx.ProblemDetails.Instance = null; // concrete paths may contain share tokens
            ctx.ProblemDetails.Extensions.TryAdd("correlationId", ctx.HttpContext.TraceIdentifier);
        });

        // Singleton so the short result cache is shared across probes (AddCheck<T> resolves registered instances).
        services.AddSingleton<StorageHealthCheck>();
        services.AddHealthChecks().AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);
        return services;
    }

    public static void ValidateEnvironmentRules(this WebApplication app)
    {
        var downloads = app.Services.GetRequiredService<IOptions<DownloadOptions>>().Value;
        if (downloads.Mode == DownloadMode.S3Presigned && !app.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("Downloads:Mode=S3Presigned is allowed only in the Development environment.");
        }
    }

    private static RateLimitPartition<string> PerClient(HttpContext context, int permitsPerMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });

    private static bool IsExactOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && !origin.Contains('*', StringComparison.Ordinal)
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        && !origin.EndsWith('/');
}
