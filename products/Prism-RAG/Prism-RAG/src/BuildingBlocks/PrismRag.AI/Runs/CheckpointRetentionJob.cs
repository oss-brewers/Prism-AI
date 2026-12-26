using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.AI.Runs;

/// <summary>How often finished runs lose their older checkpoints.</summary>
public sealed record CheckpointRetentionOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Runs:CheckpointRetention";

    /// <summary>The time between two passes.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Keeps the latest checkpoint of every finished run and deletes the rest (design document 04, section 6.5). A run that
/// is still active keeps all of its checkpoints. It works across workspaces, in a system scope, on hosts with the
/// <c>runs</c> role.
/// </summary>
internal sealed partial class CheckpointRetentionJob(IServiceScopeFactory scopes, SystemScope system, CheckpointRetentionOptions options, TimeProvider clock, ILogger<CheckpointRetentionJob> logger, RoleGate? gate = null) : BackgroundService
{
    private const string Prune = """
        DELETE FROM workflow_checkpoints c
        USING runs r
        WHERE c.run_id = r.id
          AND r.status IN ('succeeded', 'failed', 'cancelled', 'expired')
          AND c.checkpoint_id <> (
              SELECT k.checkpoint_id FROM workflow_checkpoints k
              WHERE k.run_id = c.run_id
              ORDER BY k.position DESC
              LIMIT 1)
        """;

    /// <summary>Deletes the checkpoints finished runs no longer need, and says how many.</summary>
    public async Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        using (system.Begin("checkpoint retention: the older checkpoints of finished runs"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            return await context.Database.ExecuteSqlRawAsync(Prune, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate?.IsEnabled(HostRoles.Runs) != true)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.Interval, clock, stoppingToken).ConfigureAwait(false);
            try
            {
                var deleted = await PruneAsync(stoppingToken).ConfigureAwait(false);
                LogPruned(logger, deleted);
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Checkpoint retention deleted {Count} checkpoints of finished runs")]
    private static partial void LogPruned(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Checkpoint retention failed; it tries again at the next pass")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
