using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Jobs;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>Deletes the artefacts of test publications that expired (L04, section 9), sparing one that a test run still waits on: a run whose link
/// has no final status keeps the artefact it runs.</summary>
public sealed class ArtefactSweep(StudioDataSource source)
{
    /// <summary>Deletes what expired; answers how many.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var delete = tx.Command("""
            DELETE FROM prism_studio.published_artefacts
             WHERE test_expires_at < now()
               AND NOT EXISTS (SELECT 1 FROM prism_studio.run_links r
                                WHERE r.workspace_id = published_artefacts.workspace_id
                                  AND r.artefact_name = published_artefacts.name AND r.artefact_version = published_artefacts.version
                                  AND r.final_status IS NULL)
            """);
        var deleted = await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return deleted;
    }
}

/// <summary>Runs <see cref="ArtefactSweep"/> every five minutes under the lease <c>artefact-sweep</c>, so that one instance sweeps at a time.</summary>
public sealed partial class ArtefactSweepService(ILeaseStore leases, ArtefactSweep sweep, TimeProvider time, ILogger<ArtefactSweepService> logger) : BackgroundService
{
    /// <summary>The lease.</summary>
    public const string Lease = "artefact-sweep";

    /// <summary>How long between passes.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(5);

    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(Lease, _holder, Period, stoppingToken))
                {
                    await sweep.SweepOnceAsync(stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(Period, time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the artefact sweep failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}
