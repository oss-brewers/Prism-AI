using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Platform.Maintenance;

/// <summary>
/// Keeps the partitioned tables of every module (WP-2.7) on the scheduler role: when the host starts and once a day, it
/// makes the coming months' partitions and drops those beyond each table's retention, through
/// <see cref="PartitionMaintenance"/>.
/// </summary>
internal sealed partial class PartitionMaintenanceJob(PartitionMaintenance maintenance, TimeProvider timeProvider, ILogger<PartitionMaintenanceJob> logger, HostRoleOptions? roles = null) : BackgroundService
{
    /// <summary>How often the partitions are kept.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A host without roles, such as a test host, is not the scheduler.
        if (roles is null || !roles.Roles.HasFlag(HostRoles.Scheduler))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, timeProvider);
        do
        {
            try
            {
                var results = await maintenance.RunAsync(stoppingToken).ConfigureAwait(false);
                foreach (var result in results)
                {
                    LogKept(logger, result.Table, result.Dropped.Count);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Kept the partitions of {Table}: {Dropped} dropped.")]
    private static partial void LogKept(ILogger logger, string table, int dropped);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The maintenance of the partitioned tables failed; the next run tries again.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
