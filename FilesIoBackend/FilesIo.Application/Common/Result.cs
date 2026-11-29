namespace FilesIo.Application.Common;

public enum ErrorKind
{
    Validation,
    NotFound,
    Conflict,
    Gone,
    CapacityExceeded,
    Unavailable,
}

/// <param name="Code">Stable machine-readable code, e.g. <c>upload_expired</c>.</param>
/// <param name="Errors">Field validation errors (only for <see cref="ErrorKind.Validation"/>).</param>
public sealed record AppError(ErrorKind Kind, string Code, string Message, IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static AppError Validation(string field, string message) =>
        new(ErrorKind.Validation, "validation_failed", "One or more validation errors occurred.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    public static AppError Validation(IReadOnlyDictionary<string, string[]> errors) =>
        new(ErrorKind.Validation, "validation_failed", "One or more validation errors occurred.", errors);

    public static readonly AppError UploadNotFound = new(ErrorKind.NotFound, "upload_not_found", "Upload not found.");
    public static readonly AppError FileNotFound = new(ErrorKind.NotFound, "file_not_found", "File not found.");
    public static readonly AppError UploadExpired = new(ErrorKind.Gone, "upload_expired", "The upload session has expired.");
    public static readonly AppError FileExpired = new(ErrorKind.Gone, "file_expired", "The file has expired.");
    public static readonly AppError StorageUnavailable = new(ErrorKind.Unavailable, "storage_unavailable", "Storage is temporarily unavailable. Retry later.");
}

public readonly record struct Result<T>
{
    private Result(T? value, AppError? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }

    public AppError? Error { get; }

    public bool IsSuccess => Error is null;

    public static Result<T> Success(T value) => new(value, null);

    public static Result<T> Failure(AppError error) => new(default, error);

    public static implicit operator Result<T>(T value) => Success(value);

    public static implicit operator Result<T>(AppError error) => Failure(error);
}

/// <summary>Marker for operations with no payload.</summary>
public readonly record struct Unit
{
    public static readonly Unit Value;
}
