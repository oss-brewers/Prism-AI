using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The PostgreSQL stores of Prism-Agents over one set of databases (design 02, sections 4 to 7; STO-2): the run store, the step journal, the
/// session, tenant, audit, file, agent-version and tenant-data stores, the management reader and the deployment lock. They share one clock and one set of instruments; every store
/// reaches the database only through a tenant's session. Durable: <see cref="Descriptor"/> says so.</summary>
public sealed class PostgreSqlStores : IAsyncDisposable, IDisposable
{
    private readonly StoreMetrics _metrics;
    private readonly DefaultTenantConnectionResolver? _owned;

    /// <summary>Creates the stores over the databases a resolver names.</summary>
    /// <param name="connections">Which database holds each tenant.</param>
    /// <param name="options">The settings: the command timeout.</param>
    /// <param name="time">The host's clock, for the times the stores set themselves.</param>
    /// <param name="content">The redaction and encryption of content (design 02, section 9); none when null.</param>
    /// <param name="files">The limits of a file's write (design 10, section 15); the defaults of <c>Prism:Agents:Files</c> when null.</param>
    public PostgreSqlStores(ITenantConnectionResolver connections, PostgreSqlStoreOptions options, TimeProvider time, ContentProtector? content = null, FileLimits? files = null)
        : this(connections, options, time, content, files, owned: null)
    {
    }

    private PostgreSqlStores(ITenantConnectionResolver connections, PostgreSqlStoreOptions options, TimeProvider time, ContentProtector? content, FileLimits? files,
        DefaultTenantConnectionResolver? owned)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _owned = owned;
        _metrics = new StoreMetrics(this);
        Connections = connections;
        Content = content ?? ContentProtector.None;
        var db = new PostgreSqlDatabase(connections, options, time, _metrics, Content, files ?? FileLimits.Default);
        Runs = new PostgreSqlRunStore(db);
        Journal = new PostgreSqlStepJournal(db);
        Sessions = new PostgreSqlSessionStore(db);
        Tenants = new PostgreSqlTenantStore(db);
        Audit = new PostgreSqlAuditStore(db);
        Files = new PostgreSqlFileStore(db);
        ContextItems = new PostgreSqlContextItemStore(db);
        AgentVersions = new PostgreSqlAgentVersionStore(db);
        Management = new PostgreSqlManagementReader(db);
        Quotas = new QuotaReconciler(db);
        Rekey = new ContentRekeyService(db);
        Data = new PostgreSqlTenantDataStore(db);
        Lock = new PostgreSqlDeploymentLock(db);
    }

    /// <summary>What every PostgreSQL store says of itself: <c>postgresql</c>, durable.</summary>
    public static StoreDescriptor Descriptor { get; } = new("postgresql", Durable: true);

    /// <summary>The name of the meter of the stores' round trips and time (design 02, section 12): <c>prism.agents.store.round_trips</c> and
    /// <c>prism.agents.store.duration</c>, tagged with the operation. Each set of stores has a meter of its own, whose scope is the set.</summary>
    public static string MeterName => StoreMetrics.MeterName;

    /// <summary>Which database holds each tenant.</summary>
    public ITenantConnectionResolver Connections { get; }

    /// <summary>The redaction and encryption of content that every store applies.</summary>
    public ContentProtector Content { get; }

    /// <summary>Re-encrypts a tenant's content under its current key (design 02, section 9).</summary>
    public ContentRekeyService Rekey { get; }

    /// <summary>The runs.</summary>
    public IRunStore Runs { get; }

    /// <summary>The step journal.</summary>
    public IStepJournal Journal { get; }

    /// <summary>The sessions and their messages.</summary>
    public ISessionStore Sessions { get; }

    /// <summary>The tenants, their settings and quotas.</summary>
    public ITenantStore Tenants { get; }

    /// <summary>The audit trail.</summary>
    public IAuditStore Audit { get; }

    /// <summary>The files.</summary>
    public IFileStore Files { get; }

    /// <summary>The context items of runs (WP-5.3).</summary>
    public IContextItemStore ContextItems { get; }

    /// <summary>The versions of agents.</summary>
    public IAgentVersionStore AgentVersions { get; }

    /// <summary>The reader across tenants.</summary>
    public IManagementReader Management { get; }

    /// <summary>The recount of the quota on concurrent runs from the run records (WP-3.4).</summary>
    public QuotaReconciler Quotas { get; }

    /// <summary>What a tenant's life needs: retention, erasure and operations (WP-3.10).</summary>
    public ITenantDataStore Data { get; }

    /// <summary>The deployment lock, an advisory lock in the shared database, under which one process at a time runs retention (WP-3.10).</summary>
    public Hosting.IDeploymentLock Lock { get; }

    /// <summary>Creates the stores over one shared database, with a resolver of their own that they dispose.</summary>
    /// <param name="connectionString">The application role's connection string.</param>
    /// <param name="time">The clock; the system's when null.</param>
    /// <param name="configure">Changes to the settings.</param>
    /// <param name="content">The redaction and encryption of content; none when null.</param>
    /// <param name="files">The limits of a file's write; the defaults when null.</param>
    /// <returns>The stores.</returns>
    /// <exception cref="AgentConfigurationException">The settings are not valid: among them, a connection string that asks for no TLS with
    /// verification of the server while <see cref="PostgreSqlStoreOptions.AllowInsecureTransport"/> is off (design 09, section 11).</exception>
    public static PostgreSqlStores Create(string connectionString, TimeProvider? time = null, Action<PostgreSqlStoreOptions>? configure = null, ContentProtector? content = null,
        FileLimits? files = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var options = new PostgreSqlStoreOptions { ConnectionString = connectionString };
        configure?.Invoke(options);

        // The settings are checked as a host's are at start-up, the TLS rule among them, since no host validates them here (WP-9.4, R-15).
        if (new PostgreSqlStoreOptionsValidator().Collect(options).ToList() is { Count: > 0 } errors)
        {
            throw new AgentConfigurationException(errors);
        }

        var resolver = new DefaultTenantConnectionResolver(options);
        return new PostgreSqlStores(resolver, options, time ?? TimeProvider.System, content, files, resolver);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _metrics.Dispose();
        _owned?.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _metrics.Dispose();
        if (_owned is not null)
        {
            await _owned.DisposeAsync();
        }
    }
}
