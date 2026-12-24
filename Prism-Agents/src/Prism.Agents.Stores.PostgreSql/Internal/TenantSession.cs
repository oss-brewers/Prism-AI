using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using Npgsql;
using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql.Internal;

/// <summary>The only way a store reaches the database (design 02, section 7; WP-3.2): a pooled connection of the tenant's database, for one tenant,
/// or for the management scope. Every batch it makes begins with <c>CALL prism_agents.enter_session</c>, which sets <c>prism.tenant_id</c> and
/// <c>prism.scope</c> for that batch's transaction only, so that the setting travels with the statements in one round trip (design 02, section 12).
/// Outside an explicit transaction a batch is a transaction of its own; work that must span batches calls <see cref="BeginAsync"/>.</summary>
internal sealed class TenantSession : IAsyncDisposable
{
    private const string Enter = "CALL prism_agents.enter_session($1, $2)";
    private readonly string _tenant;
    private readonly string _scope;
    private readonly int _timeout;
    private readonly StoreMetrics _metrics;
    private readonly string _operation;

    private TenantSession(NpgsqlConnection connection, string tenant, string scope, int timeout, StoreMetrics metrics, string operation)
    {
        Connection = connection;
        _tenant = tenant;
        _scope = scope;
        _timeout = timeout;
        _metrics = metrics;
        _operation = operation;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction? Transaction { get; private set; }

    /// <summary>Opens a session of one tenant.</summary>
    public static ValueTask<TenantSession> ForTenantAsync(NpgsqlDataSource source, TenantId tenant, int timeout, StoreMetrics metrics, string operation, CancellationToken ct) =>
        OpenAsync(source, Wire.Tenant(tenant), string.Empty, timeout, metrics, operation, ct);

    /// <summary>Opens a session that reads across tenants (scope <c>management</c>): only the management reader and the quota reconciler open one
    /// (TEN-14), on a data source of the management role, since the database honours the scope for that role alone (WP-9.4, R-25).</summary>
    public static ValueTask<TenantSession> ForManagementAsync(NpgsqlDataSource source, int timeout, StoreMetrics metrics, string operation, CancellationToken ct) =>
        OpenAsync(source, string.Empty, "management", timeout, metrics, operation, ct);

    /// <summary>Opens a session of no tenant and no scope, for the one table that no tenant owns (<c>agent_versions</c>): every tenant-owned table
    /// shows it nothing.</summary>
    public static ValueTask<TenantSession> ForNoTenantAsync(NpgsqlDataSource source, int timeout, StoreMetrics metrics, string operation, CancellationToken ct) =>
        OpenAsync(source, string.Empty, string.Empty, timeout, metrics, operation, ct);

    /// <summary>A batch of one statement after the session's setting.</summary>
    public NpgsqlBatch Command(string sql, params object?[] parameters) => Batch((sql, parameters));

    /// <summary>A batch of statements after the session's setting, which the server runs as one transaction unless <see cref="BeginAsync"/> began one.</summary>
    public NpgsqlBatch Batch(params (string Sql, object?[] Parameters)[] statements)
    {
        var batch = new NpgsqlBatch(Connection, Transaction) { Timeout = _timeout };
        var enter = new NpgsqlBatchCommand(Enter);
        enter.Parameters.Add(new NpgsqlParameter { Value = _tenant });
        enter.Parameters.Add(new NpgsqlParameter { Value = _scope });
        batch.BatchCommands.Add(enter);
        foreach (var (sql, parameters) in statements)
        {
            var command = new NpgsqlBatchCommand(sql);
            foreach (var value in parameters)
            {
                command.Parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value ?? DBNull.Value });
            }

            batch.BatchCommands.Add(command);
        }

        return batch;
    }

    /// <summary>Runs a batch and reads its results: one round trip.</summary>
    public async Task<NpgsqlDataReader> ReadAsync(NpgsqlBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        _metrics.RoundTrip(_operation);
        return await batch.ExecuteReaderAsync(ct);
    }

    /// <summary>Runs a batch for its effect: one round trip.</summary>
    public async Task<int> ExecuteAsync(NpgsqlBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        _metrics.RoundTrip(_operation);
        return await batch.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Begins an explicit transaction for work that spans batches; its <c>BEGIN</c> travels with the next batch.</summary>
    public async Task BeginAsync(CancellationToken ct) => Transaction ??= await Connection.BeginTransactionAsync(ct);

    /// <summary>Commits the explicit transaction, if one was begun: one round trip.</summary>
    public async Task CommitAsync(CancellationToken ct)
    {
        if (Transaction is not null)
        {
            _metrics.RoundTrip(_operation);
            await Transaction.CommitAsync(ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Transaction is not null)
        {
            await Transaction.DisposeAsync();
        }

        await Connection.DisposeAsync();
    }

    private static async ValueTask<TenantSession> OpenAsync(NpgsqlDataSource source, string tenant, string scope, int timeout, StoreMetrics metrics, string operation, CancellationToken ct) =>
        new(await source.OpenConnectionAsync(ct), tenant, scope, timeout, metrics, operation);
}

/// <summary>The instruments of the stores' time budget (design 02, section 12; NFR-PERF-4): the round trips and the store time of each operation,
/// tagged with the operation, from which a step's total is the sum of its operations.</summary>
internal sealed class StoreMetrics : IDisposable
{
    /// <summary>The name of the meter.</summary>
    public const string MeterName = "Prism.Agents.Stores.PostgreSql";

    private readonly Meter _meter;
    private readonly Counter<long> _roundTrips;
    private readonly Histogram<double> _duration;

    /// <summary>Creates the instruments, on a meter whose scope is the stores that report them, so that a listener can tell two sets of stores apart.</summary>
    public StoreMetrics(object scope)
    {
        _meter = new Meter(new MeterOptions(MeterName) { Version = "1.0", Scope = scope });
        _roundTrips = _meter.CreateCounter<long>("prism.agents.store.round_trips", "{round_trip}", "Round trips to the database, by store operation.");
        _duration = _meter.CreateHistogram<double>("prism.agents.store.duration", "ms", "Time spent in a store operation, from opening the connection to the last result.");
    }

    public void RoundTrip(string operation) => _roundTrips.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public void Duration(string operation, TimeSpan elapsed) => _duration.Record(elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("operation", operation));

    public void Dispose() => _meter.Dispose();
}

/// <summary>What every store shares: the tenant's database, the clock, the command timeout and the instruments; and the one place where a driver's
/// failure becomes a port exception (design 03, section 4): none escapes a store.</summary>
internal sealed class PostgreSqlDatabase(ITenantConnectionResolver connections, PostgreSqlStoreOptions options, TimeProvider time, StoreMetrics metrics,
    ContentProtector content, FileLimits files)
{
    public TimeProvider Time { get; } = time;

    /// <summary>Redaction and encryption of content (design 02, section 9).</summary>
    public ContentProtector Content { get; } = content;

    /// <summary>The limits of a file's write (design 10, section 15).</summary>
    public FileLimits Files { get; } = files;

    public ITenantConnectionResolver Connections { get; } = connections;

    public int TimeoutSeconds { get; } = (int)Math.Ceiling(options.CommandTimeout.TotalSeconds);

    public StoreMetrics Metrics { get; } = metrics;

    public async ValueTask<T> RunAsync<T>(TenantId tenant, string operation, Func<TenantSession, ValueTask<T>> work, CancellationToken ct)
    {
        Wire.Tenant(tenant);
        return await MeasureAsync(operation, async () =>
        {
            var source = AsNpgsql(await Connections.ResolveAsync(tenant, ct));
            await using var session = await TenantSession.ForTenantAsync(source, tenant, TimeoutSeconds, Metrics, operation, ct);
            var result = await work(session);
            await session.CommitAsync(ct);
            return result;
        });
    }

    /// <summary>Every database as the management role reaches it (WP-9.4, R-25): the only data sources a session of the management scope opens,
    /// since the database ignores the application role's setting of the scope.</summary>
    /// <exception cref="AgentException"><c>configuration.invalid</c>: the deployment gives no management connection.</exception>
    public async ValueTask<IReadOnlyList<DbDataSource>> ManagementDatabasesAsync(CancellationToken ct) =>
        await Connections.ListManagementDatabasesAsync(ct) is { Count: > 0 } databases
            ? databases
            : throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                $"Reads across tenants need a login of the role prism_agents_management, and none is configured: set {PostgreSqlStoreOptions.SectionName}:ManagementConnectionString " +
                "(or have the host's ITenantConnectionResolver list the management databases). The application role's setting of the scope is ignored by the database (WP-9.4, R-25)."));

    public async ValueTask<T> RunManagementAsync<T>(DbDataSource database, string operation, Func<TenantSession, ValueTask<T>> work, CancellationToken ct) =>
        await MeasureAsync(operation, async () =>
        {
            await using var session = await TenantSession.ForManagementAsync(AsNpgsql(database), TimeoutSeconds, Metrics, operation, ct);
            return await work(session);
        });

    public async ValueTask<T> RunNoTenantAsync<T>(string operation, Func<TenantSession, ValueTask<T>> work, CancellationToken ct) =>
        await MeasureAsync(operation, async () =>
        {
            await using var session = await TenantSession.ForNoTenantAsync(AsNpgsql(Connections.SharedDatabase), TimeoutSeconds, Metrics, operation, ct);
            return await work(session);
        });

    /// <summary>Maps a failure of the database to the port exceptions of design 01, section 8, and the errors the functions of the schema raise to
    /// the contract's: PA404 and PA409 to <see cref="InvalidOperationException"/>, PA412 to <c>settings.version_conflict</c>.</summary>
    public static Exception Map(Exception exception) => exception switch
    {
        PostgresException { SqlState: "PA404" or "PA409" } refused => new InvalidOperationException(refused.MessageText, refused),
        PostgresException { SqlState: "PA412" } stale => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SettingsVersionConflict, stale.MessageText), stale),
        NpgsqlException { InnerException: TimeoutException } or TimeoutException =>
            new TimeoutPortException("The database did not answer within the command timeout (Prism:Agents:Stores:PostgreSql:CommandTimeout). A retry can succeed.", exception),
        NpgsqlException { IsTransient: true } or SocketException =>
            new TransientPortException("The database could not be reached or ended the operation. A retry can succeed.", exception),
        PostgresException postgres => new PermanentPortException($"The database refused the operation ({postgres.SqlState}): {postgres.MessageText}", exception),
        _ => new PermanentPortException($"The database failed the operation: {exception.Message}", exception),
    };

    internal static NpgsqlDataSource AsNpgsql(DbDataSource source) => source as NpgsqlDataSource
        ?? throw new InvalidOperationException($"The PostgreSQL stores need an NpgsqlDataSource; the connection resolver returned a {source?.GetType().Name ?? "null"}.");

    private async ValueTask<T> MeasureAsync<T>(string operation, Func<ValueTask<T>> work)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return await work();
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or SocketException)
        {
            throw Map(exception);
        }
        finally
        {
            Metrics.Duration(operation, System.Diagnostics.Stopwatch.GetElapsedTime(started));
        }
    }
}
