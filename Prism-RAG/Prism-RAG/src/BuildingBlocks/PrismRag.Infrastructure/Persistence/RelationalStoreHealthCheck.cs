using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// The relational store's part of readiness (NFR-AVAIL-008, design document 07, section 9): healthy when the database
/// answers a query within <see cref="Timeout"/>, unhealthy otherwise. A database that accepts connections but does not
/// answer, as a paused or overloaded server does, fails the check within the bound instead of holding the probe until
/// the container's health check gives up; liveness does not include it.
/// </summary>
public sealed class RelationalStoreHealthCheck(PersistenceOptions options) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "database";

    /// <summary>
    /// How long the database has to answer. Shorter than the four seconds the container's health check waits for
    /// <c>/health/ready</c>, so that the answer is "not ready" rather than no answer.
    /// </summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(2);

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var failure = context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy;
        var query = QueryAsync(cancellationToken);
        _ = query.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            // The wait is bounded as well as the query: a connection to a server that does not answer can be slow to
            // notice its cancellation, and the probe answers without waiting for it.
            await query.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is TimeoutException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new HealthCheckResult(failure, $"The database did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            return new HealthCheckResult(failure, "The database cannot be reached.", exception);
        }
    }

    // The query, cancelled once the bound has passed; it owns its token source, so that the cancellation reaches the
    // connection even after the probe has answered.
    private async Task QueryAsync(CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(Timeout);
        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(bound.Token).ConfigureAwait(false);
            var command = new NpgsqlCommand("SELECT 1", connection);
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteScalarAsync(bound.Token).ConfigureAwait(false);
            }
        }
    }
}
