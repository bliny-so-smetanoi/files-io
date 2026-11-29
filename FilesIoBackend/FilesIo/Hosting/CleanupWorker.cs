using FilesIo.Application.Options;
using FilesIo.Application.Uploads;
using Microsoft.Extensions.Options;

namespace FilesIo.Hosting;

/// <summary>Periodically runs <see cref="ExpiredDataCleanup"/>. Failures are logged and retried on the next tick.</summary>
internal sealed partial class CleanupWorker(
    ExpiredDataCleanup cleanup,
    IOptions<UploadOptions> options,
    TimeProvider timeProvider,
    ILogger<CleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.CleanupInterval, timeProvider);
        do
        {
            try
            {
                await cleanup.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A background loop must survive any single failure.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(EventId = 3100, Level = LogLevel.Error, Message = "Cleanup run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
