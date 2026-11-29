namespace FilesIo.Application.Abstractions;

public enum ObjectStorageErrorKind
{
    /// <summary>The object or multipart upload does not exist.</summary>
    NotFound,

    /// <summary>Transient or unknown provider failure; outcome of a mutation may be ambiguous.</summary>
    Unavailable,
}

public sealed class ObjectStorageException : Exception
{
    public ObjectStorageException()
    {
    }

    public ObjectStorageException(string message)
        : base(message)
    {
    }

    public ObjectStorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ObjectStorageException(ObjectStorageErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public ObjectStorageErrorKind Kind { get; } = ObjectStorageErrorKind.Unavailable;
}
