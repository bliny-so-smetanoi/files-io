using FilesIo.Application.Common;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FilesIo.Endpoints;

internal static class ResultMapping
{
    public static IResult ToProblem(this AppError error, HttpContext context)
    {
        if (error.Kind == ErrorKind.Validation && error.Errors is not null)
        {
            return TypedResults.ValidationProblem(
                error.Errors,
                title: error.Message,
                extensions: Extensions(error, context));
        }

        var status = error.Kind switch
        {
            ErrorKind.Validation => StatusCodes.Status400BadRequest,
            ErrorKind.NotFound => StatusCodes.Status404NotFound,
            ErrorKind.Conflict => StatusCodes.Status409Conflict,
            ErrorKind.Gone => StatusCodes.Status410Gone,
            ErrorKind.CapacityExceeded => StatusCodes.Status503ServiceUnavailable,
            ErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };

        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            context.Response.Headers.RetryAfter = "30";
        }

        return TypedResults.Problem(
            statusCode: status,
            title: error.Message,
            extensions: Extensions(error, context));
    }

    public static IResult ToHttp<T>(this Result<T> result, HttpContext context, Func<T, IResult> onSuccess) =>
        result.IsSuccess ? onSuccess(result.Value!) : result.Error!.ToProblem(context);

    public static ProblemHttpResult MissingCapability() => TypedResults.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "An upload token is required (Authorization: Bearer <uploadToken>).",
        extensions: new Dictionary<string, object?> { ["code"] = "upload_token_required" });

    private static Dictionary<string, object?> Extensions(AppError error, HttpContext context) => new(StringComparer.Ordinal)
    {
        ["code"] = error.Code,
        ["correlationId"] = context.TraceIdentifier,
    };
}
