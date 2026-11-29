namespace FilesIo.Application.Uploads;

/// <summary>Persisted session state. "Completing" is transient and exists only while the session lock is held.</summary>
public enum UploadState
{
    Uploading = 0,
    Completed = 1,
    Aborted = 2,
    Failed = 3,
}

/// <summary>
/// Striped in-process locks serializing complete/abort per session without a global lock across network calls.
/// Valid because the API runs as a single instance (documented constraint).
/// </summary>
internal sealed class SessionLocks : IDisposable
{
    private readonly SemaphoreSlim[] _stripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public SemaphoreSlim For(string uploadId) =>
        _stripes[(uint)StringComparer.Ordinal.GetHashCode(uploadId) % (uint)_stripes.Length];

    public void Dispose()
    {
        foreach (var stripe in _stripes)
        {
            stripe.Dispose();
        }
    }
}
