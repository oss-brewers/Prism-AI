using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Following;

/// <summary>An open link to check: a run Studio has not seen end.</summary>
public sealed record OpenLink(WorkspaceId Workspace, RunId Run, Guid? App, Guid? Session, DateTimeOffset StartedAt);

/// <summary>The job <c>run-reconcile</c> (T3.4; L07, section 2): a link without a final status whose run the component reports as terminal gets its
/// status and cost, and its session is released, for a run whose follower died.</summary>
public sealed partial class RunReconciler(StudioDataSource source, SystemScope system, IAgentPlane agents, RunTurnWriter writer, TimeProvider time,
    ILogger<RunReconciler> logger)
{
    /// <summary>How old an open link must be before it is checked: a follower has had time to end it.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>Checks the open links older than the grace; the number it ended.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct, TimeSpan? grace = null)
    {
        var open = new List<OpenLink>();
        using (system.Begin("run-reconcile"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var command = tx.Command("""
                SELECT workspace_id, run_id, app_id, session_id, started_at FROM prism_studio.run_links
                 WHERE final_status IS NULL AND component = 'agents' AND started_at < @before ORDER BY started_at LIMIT 200
                """);
            command.Parameters.AddWithValue("before", time.GetUtcNow() - (grace ?? Grace));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                open.Add(new OpenLink(new WorkspaceId(reader.GetString(0)), new RunId(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4)));
            }
        }

        var ended = 0;
        foreach (var link in open)
        {
            var principal = new Principal(link.Workspace, "system:reconcile", PrincipalKind.System).WithPermissions(["runs.read"]);
            try
            {
                var info = await agents.GetRunAsync(principal, link.Run, ct);
                var status = info is null ? "unknown" : info.Status.ToLowerInvariant();
                if (info is null || status is "completed" or "failed" or "cancelled")
                {
                    await writer.EndAsync(new FollowedRun(link.Workspace, link.Run, link.App ?? Guid.Empty, link.Session), status, info?.Cost, ct);
                    ended++;
                }
            }
            catch (PlaneException exception)
            {
                LogUnreadable(logger, link.Run.Value, exception.Error.Code);
            }
        }

        return ended;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The run {Run} could not be read to reconcile it ({Code}).")]
    private static partial void LogUnreadable(ILogger logger, string run, string code);
}

/// <summary>Keeps the monthly partitions of <c>messages</c> and <c>run_links</c> two months ahead (L02, section 8).</summary>
public sealed class PartitionMaintenance(StudioDataSource source)
{
    /// <summary>Makes the partitions that are missing; the number made.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        var made = 0;
        foreach (var table in new[] { "messages", "run_links" })
        {
            await using var command = tx.Command("SELECT prism_studio.create_month_partitions(@t, current_date, 3)");
            command.Parameters.AddWithValue("t", table);
            made += (int)(await command.ExecuteScalarAsync(ct))!;
        }

        await tx.CommitAsync(ct);
        return made;
    }
}

/// <summary>Runs the apps role's periodic work under leases, so that one instance does each: reconciling open links and sweeping the runs left by
/// their users every minute, and the partitions and the retention of sessions (T9.1) every hour.</summary>
public sealed partial class AppsMaintenanceService(ILeaseStore leases, RunReconciler reconciler, LeaveCanceller leaving, PartitionMaintenance partitions,
    TimeProvider time, ILogger<AppsMaintenanceService> logger, Chat.SessionRetention? retention = null) : BackgroundService
{
    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastPartitions = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync("apps.maintenance", _holder, TimeSpan.FromMinutes(2), stoppingToken))
                {
                    await reconciler.RunOnceAsync(stoppingToken);
                    await leaving.SweepAsync(stoppingToken);
                    if (time.GetUtcNow() - lastPartitions > TimeSpan.FromHours(1))
                    {
                        await partitions.RunOnceAsync(stoppingToken);
                        if (retention is not null)
                        {
                            await retention.RunOnceAsync(stoppingToken);
                        }

                        lastPartitions = time.GetUtcNow();
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the apps role's maintenance failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}
