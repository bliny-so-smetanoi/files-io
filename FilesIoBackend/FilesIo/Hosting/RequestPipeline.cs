using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace FilesIo.Hosting;

/// <summary>
/// Correlation ID, response hardening and request logging. Logs route templates only
/// (never concrete paths, which contain share tokens), method, status and duration.
/// </summary>
internal sealed partial class RequestPipelineMiddleware
{
    public const string CorrelationHeader = "X-Correlation-ID";

    /// <summary>JSON control requests are tiny; file bytes never pass through the API.</summary>
    public const long MaxRequestBodyBytes = 64 * 1024;

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestPipelineMiddleware> _logger;

    public RequestPipelineMiddleware(RequestDelegate next, ILogger<RequestPipelineMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context);
        context.TraceIdentifier = correlationId;

        context.Response.OnStarting(static state =>
        {
            var ctx = (HttpContext)state;
            var headers = ctx.Response.Headers;
            headers[CorrelationHeader] = ctx.TraceIdentifier;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Resource-Policy"] = "same-site";
            return Task.CompletedTask;
        }, context);

        if (context.Request.ContentLength > MaxRequestBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        {
            bodyLimit.MaxRequestBodySize = MaxRequestBodyBytes;
        }

        var started = Stopwatch.GetTimestamp();
        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            try
            {
                await _next(context).ConfigureAwait(false);
            }
            finally
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
                var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                LogRequest(_logger, context.Request.Method, route, context.Response.StatusCode, elapsedMs);
            }
        }
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        var incoming = context.Request.Headers[CorrelationHeader].ToString();
        if (incoming.Length is > 0 and <= 64 && SafeId().IsMatch(incoming))
        {
            return incoming;
        }

        return Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeId();

    [LoggerMessage(EventId = 100, Level = LogLevel.Information, Message = "HTTP {Method} {Route} responded {StatusCode} in {ElapsedMs:0.0} ms")]
    private static partial void LogRequest(ILogger logger, string method, string route, int statusCode, double elapsedMs);
}
