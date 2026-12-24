using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// Housekeeping that no request does. Returns jobs whose lease ran out to <c>ready</c>, so that the counts are
/// right and the jobs are found by the index of ready jobs; sets aside jobs whose lease ran out on their last
/// allowed lease, because their workers kept dying; and removes events that every subscription has received once
/// they are older than the retention. A job with a lease that ran out can be leased again before the reaper runs;
/// the next lease counts the attempt either way.
/// </summary>
internal sealed partial class LeaseReaper(QueueDatabase database, TimeProvider timeProvider, ILogger<LeaseReaper> logger) : BackgroundService
{
    private const string Return = """
        UPDATE jobs
        SET status = 'ready', lease_token = NULL, lease_owner = NULL, lease_until = NULL, available_at = @now,
            last_error = coalesce(last_error, 'The lease ran out before the job was finished.')
        WHERE status = 'leased' AND lease_until <= @now AND attempt < max_attempts
        """;

    private const string Exhausted = """
        WITH dead AS (
            DELETE FROM jobs
            WHERE status = 'leased' AND lease_until <= @now AND attempt >= max_attempts
            RETURNING id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, enqueued_at)
        INSERT INTO job_dead_letters (id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, reason, enqueued_at, dead_at)
        SELECT id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt,
               'The lease ran out on the last allowed lease: the workers that held the job stopped without finishing it.', enqueued_at, @now
        FROM dead
        """;

    private const string Delivered = """
        DELETE FROM bus_events e
        WHERE e.published_at < @before
          AND NOT EXISTS (SELECT FROM bus_deliveries d WHERE d.event_sequence = e.sequence)
        """;

    /// <summary>Does one round of housekeeping and says what it did.</summary>
    public async Task<ReaperRound> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var returned = await database.ExecuteAsync(Return, cancellationToken, ("now", now)).ConfigureAwait(false);
        var exhausted = await database.ExecuteAsync(Exhausted, cancellationToken, ("now", now)).ConfigureAwait(false);
        var removed = await database.ExecuteAsync(Delivered, cancellationToken, ("before", now - database.Options.EventRetention)).ConfigureAwait(false);
        if (returned + exhausted > 0)
        {
            LogRound(logger, returned, exhausted);
        }

        return new ReaperRound(returned, exhausted, removed);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is Npgsql.NpgsqlException or Abstractions.Errors.TransientPortException or TimeoutException)
            {
                LogUnavailable(logger, exception);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await Task.Delay(database.Options.ReaperInterval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Returned {Returned} job(s) whose lease ran out; set aside {Exhausted} on their last lease")]
    private static partial void LogRound(ILogger logger, int returned, int exhausted);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The reaper cannot reach the queue database; it tries again after its interval")]
    private static partial void LogUnavailable(ILogger logger, Exception exception);
}

/// <summary>What one round of the reaper did.</summary>
/// <param name="Returned">Jobs whose lease ran out, made ready again.</param>
/// <param name="Exhausted">Jobs whose lease ran out on their last lease, set aside.</param>
/// <param name="EventsRemoved">Delivered events removed after the retention.</param>
internal sealed record ReaperRound(int Returned, int Exhausted, int EventsRemoved);

/// <summary>Healthy when the queue database answers.</summary>
internal sealed class QueueDatabaseHealthCheck(QueueDatabase database) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "queue.postgres";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.ExecuteAsync("SELECT 1", cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException or Abstractions.Errors.TransientPortException or TimeoutException)
        {
            return new HealthCheckResult(context?.Registration.FailureStatus ?? HealthStatus.Unhealthy, "The queue database cannot be reached.", exception);
        }
    }
}
