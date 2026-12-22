using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// Whether the relational store answers, as this host last found it (D-R1-03, NFR-AVAIL-008). A database that accepts
/// connections and does not answer, as a paused or overloaded server does, would hold each command of a request until its
/// command timeout; once it is found not to answer, <see cref="Lost"/> is cancelled, so that the requests waiting on it
/// end at once, and new ones are refused until it answers again (<see cref="DatabaseAvailabilityMiddleware"/>).
/// </summary>
public sealed partial class DatabaseAvailability(ILogger<DatabaseAvailability>? logger = null) : IDisposable
{
    private readonly ILogger _logger = logger ?? NullLogger<DatabaseAvailability>.Instance;
    private readonly Lock _gate = new();
    private CancellationTokenSource _lost = new();
    private TaskCompletionSource _suspected = NewSuspicion();
    private bool _available = true;

    /// <summary>Whether the database answered when it was last asked.</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                return _available;
            }
        }
    }

    /// <summary>Cancelled when the database is found not to answer; a fresh token once it answers again.</summary>
    public CancellationToken Lost
    {
        get
        {
            lock (_gate)
            {
                return _lost.Token;
            }
        }
    }

    /// <summary>
    /// Completes when a request found the database not answering (<see cref="ReportSuspected"/>), so that
    /// <see cref="DatabaseAvailabilityMonitor"/> asks it at once rather than at its next interval; a fresh task after each.
    /// </summary>
    public Task Suspected
    {
        get
        {
            lock (_gate)
            {
                return _suspected.Task;
            }
        }
    }

    /// <summary>
    /// Records that one request found the database not answering (D-R1-63). One failure of a busy database, a connection
    /// that took longer than its timeout to open, is not taken for a lost database: the monitor is woken to ask at once, and
    /// only its checks decide (<see cref="DatabaseAvailabilityMonitor.FailuresToLose"/>).
    /// </summary>
    public void ReportSuspected(string reason)
    {
        TaskCompletionSource suspected;
        lock (_gate)
        {
            if (!_available)
            {
                return;
            }

            suspected = _suspected;
            _suspected = NewSuspicion();
        }

        LogSuspected(_logger, reason);
        suspected.TrySetResult();
    }

    /// <summary>Records that the database did not answer, and cancels <see cref="Lost"/>.</summary>
    public void ReportUnavailable(string reason)
    {
        CancellationTokenSource lost;
        lock (_gate)
        {
            if (!_available)
            {
                return;
            }

            _available = false;
            lost = _lost;
        }

        LogUnavailable(_logger, reason);
        lost.Cancel();
    }

    /// <summary>Records that the database answers again.</summary>
    public void ReportAvailable()
    {
        lock (_gate)
        {
            if (_available)
            {
                return;
            }

            // The cancelled source is left to the requests that still hold its token; it holds no timer.
            _lost = new CancellationTokenSource();
            _available = true;
        }

        LogAvailable(_logger);
    }

    /// <summary>Throws <see cref="DatabaseUnavailableException"/> while the database is known not to answer, so that new work fails at once.</summary>
    /// <exception cref="DatabaseUnavailableException">The database was found not to answer, and has not answered since.</exception>
    public void ThrowIfUnavailable()
    {
        if (!IsAvailable)
        {
            throw new DatabaseUnavailableException("The database does not answer; it was found so by the host's probe and has not answered since.");
        }
    }

    /// <summary>Whether an exception says that the database could not be reached or did not answer in time.</summary>
    public static bool IsUnavailability(Exception? exception)
    {
        // Npgsql reports a server it cannot reach, or one that does not answer within the command's timeout, as a transient
        // NpgsqlException; EF Core may wrap it. A PostgresException is the server's own answer (a deadlock, a serialisation
        // failure), which says that it answers.
        var current = exception;
        while (current is not null)
        {
            if (current is NpgsqlException npgsql && npgsql.IsTransient && current is not PostgresException)
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _lost.Dispose();
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The database does not answer ({Reason}); requests that need it are answered 503 until it does")]
    private static partial void LogUnavailable(ILogger logger, string reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "The database answers again")]
    private static partial void LogAvailable(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "A request found the database not answering ({Reason}); the host asks it again now")]
    private static partial void LogSuspected(ILogger logger, string reason);

    private static TaskCompletionSource NewSuspicion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// The database is known not to answer (<see cref="DatabaseAvailability"/>): work that needs it fails at once. It is a
/// transient <see cref="NpgsqlException"/>, so that whatever already copes with an unreachable database copes with it.
/// </summary>
public sealed class DatabaseUnavailableException : NpgsqlException
{
    /// <summary>Creates the exception.</summary>
    public DatabaseUnavailableException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public DatabaseUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    public DatabaseUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <inheritdoc />
    public override bool IsTransient => true;
}

/// <summary>
/// Asks the database every <see cref="Interval"/> whether it answers, with the bound of readiness
/// (<see cref="RelationalStoreHealthCheck"/>, two seconds), and tells <see cref="DatabaseAvailability"/>: lost after
/// <see cref="FailuresToLose"/> answers in a row that did not come, so that one slow answer of a busy database is not taken
/// for a lost one; available again at the first answer. A request that found the database not answering wakes it to ask at
/// once (<see cref="DatabaseAvailability.Suspected"/>). The API host runs it.
/// </summary>
public sealed class DatabaseAvailabilityMonitor(RelationalStoreHealthCheck check, DatabaseAvailability availability, TimeProvider timeProvider) : BackgroundService
{
    /// <summary>How long after one answer the database is asked again.</summary>
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How many checks in a row must fail before the database is taken for lost.</summary>
    public const int FailuresToLose = 2;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration(RelationalStoreHealthCheck.Name, check, HealthStatus.Unhealthy, null) };
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            HealthCheckResult result;
            try
            {
                result = await check.CheckHealthAsync(context, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            if (result.Status == HealthStatus.Healthy)
            {
                failures = 0;
                availability.ReportAvailable();
            }
            else if (++failures >= FailuresToLose)
            {
                availability.ReportUnavailable(result.Description ?? "the readiness check failed");
            }

            // The next check after the interval, or at once when a request found the database not answering.
            await Task.WhenAny(Task.Delay(Interval, timeProvider, stoppingToken), availability.Suspected).ConfigureAwait(false);
            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
