using FilesIo.Application.Abstractions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FilesIo.Hosting;

/// <summary>Readiness: storage bucket reachable with the configured credentials. Result cached briefly to limit S3 calls.</summary>
internal sealed class StorageHealthCheck : IHealthCheck, IDisposable
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(15);

    private readonly IObjectStorage _storage;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, bool Healthy)? _last;

    public StorageHealthCheck(IObjectStorage storage, TimeProvider timeProvider)
    {
        _storage = storage;
        _timeProvider = timeProvider;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_last is not { } last || now - last.At > CacheDuration)
            {
                last = (now, await _storage.IsAvailableAsync(cancellationToken).ConfigureAwait(false));
                _last = last;
            }

            // No exception details or bucket names in the response.
            return last.Healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("storage unavailable");
        }
        finally
        {
            _gate.Release();
        }
    }
}
