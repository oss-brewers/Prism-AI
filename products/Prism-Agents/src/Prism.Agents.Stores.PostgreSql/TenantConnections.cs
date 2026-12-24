using System.Data.Common;
using Npgsql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Which database holds a tenant's rows (design 02, section 7; TEN-12). The default places every tenant in one shared database; a host may
/// give a tenant a database of its own, with the same schema and the same policies. A data source is a <see cref="DbDataSource"/> so that no
/// driver's type is part of the public surface (PLT-2); the PostgreSQL stores need it to be Npgsql's.</summary>
public interface ITenantConnectionResolver
{
    /// <summary>The shared database: tenants without a database of their own, and the versions of agents, which no tenant owns.</summary>
    DbDataSource SharedDatabase { get; }

    /// <summary>The database of a tenant. The same tenant always gets the same data source; none is made per call.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The data source.</returns>
    /// <exception cref="PermanentPortException">The tenant has no database.</exception>
    ValueTask<DbDataSource> ResolveAsync(TenantId tenant, CancellationToken ct);

    /// <summary>Every database the resolver names, the shared one first: the start-up check verifies each, and the management reader reads each.</summary>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The data sources.</returns>
    ValueTask<IReadOnlyList<DbDataSource>> ListDatabasesAsync(CancellationToken ct);

    /// <summary>Every database the resolver names, the shared one first, as a login of the role <c>prism_agents_management</c> reaches it: the
    /// management reader and the background services that find their work across tenants read through these and never through the application
    /// role's, whose setting of the scope the database ignores (design 02, section 7; WP-9.4, R-25). Empty by default, and then every read across
    /// tenants is refused with <c>configuration.invalid</c>.</summary>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The data sources; empty when the deployment gives no management connection.</returns>
    ValueTask<IReadOnlyList<DbDataSource>> ListManagementDatabasesAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<DbDataSource>>([]);
}

/// <summary>The resolver of <see cref="PostgreSqlStoreOptions"/>: the shared database of <c>ConnectionString</c>, and a database for each tenant of
/// <c>TenantConnectionStrings</c>. One data source per connection string, made once and disposed with the resolver; tenants that name the same
/// database share it. Every data source prepares a statement it has run twice (design 02, section 12).</summary>
public sealed class DefaultTenantConnectionResolver : ITenantConnectionResolver, IAsyncDisposable, IDisposable
{
    private readonly Dictionary<string, NpgsqlDataSource> _sources = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _tenants;
    private readonly bool _requireTenantDatabase;
    private readonly NpgsqlDataSource _shared;
    private readonly List<string> _management = [];

    /// <summary>Creates the resolver.</summary>
    /// <param name="options">The settings; <see cref="PostgreSqlStoreOptions.ConnectionString"/> is required.</param>
    public DefaultTenantConnectionResolver(PostgreSqlStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new ArgumentException($"{PostgreSqlStoreOptions.SectionName}:ConnectionString is required.", nameof(options));
        }

        _tenants = new Dictionary<string, string>(options.TenantConnectionStrings ?? [], StringComparer.Ordinal);
        _requireTenantDatabase = options.RequireTenantDatabase;
        _shared = Source(options.ConnectionString);
        if (!string.IsNullOrWhiteSpace(options.ManagementConnectionString))
        {
            _management.Add(options.ManagementConnectionString);
            foreach (var database in _tenants.GroupBy(t => t.Value, StringComparer.Ordinal).Where(g => !string.Equals(g.Key, options.ConnectionString, StringComparison.Ordinal)))
            {
                var named = database.Select(t => options.TenantManagementConnectionStrings?.GetValueOrDefault(t.Key)).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
                var management = named ?? ManagementOf(database.Key, options.ManagementConnectionString);
                if (!_management.Contains(management, StringComparer.Ordinal))
                {
                    _management.Add(management);
                }
            }
        }
    }

    /// <inheritdoc />
    public DbDataSource SharedDatabase => _shared;

    /// <inheritdoc />
    public ValueTask<DbDataSource> ResolveAsync(TenantId tenant, CancellationToken ct)
    {
        if (_tenants.TryGetValue(tenant.Value, out var connectionString))
        {
            return ValueTask.FromResult<DbDataSource>(Source(connectionString));
        }

        return _requireTenantDatabase
            ? throw new PermanentPortException($"The tenant '{tenant}' has no database of its own, and {PostgreSqlStoreOptions.SectionName}:RequireTenantDatabase is set. Add it to TenantConnectionStrings.")
            : ValueTask.FromResult<DbDataSource>(_shared);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DbDataSource>> ListDatabasesAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<DbDataSource>>([_shared, .. _tenants.Values.Distinct(StringComparer.Ordinal).Select(Source).Where(s => !ReferenceEquals(s, _shared))]);

    /// <inheritdoc />
    /// <remarks>The shared database through <see cref="PostgreSqlStoreOptions.ManagementConnectionString"/>; a tenant's own database through its
    /// entry of <see cref="PostgreSqlStoreOptions.TenantManagementConnectionStrings"/>, else through the tenant's connection string with the user
    /// name and password of the management connection.</remarks>
    public ValueTask<IReadOnlyList<DbDataSource>> ListManagementDatabasesAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<DbDataSource>>([.. _management.Select(Source)]);

    /// <summary>The management login's connection to a database the application role reaches by a connection string: that string with the user
    /// name, password and password file of the management connection.</summary>
    internal static string ManagementOf(string applicationConnectionString, string managementConnectionString)
    {
        var management = new NpgsqlConnectionStringBuilder(managementConnectionString);
        var builder = new NpgsqlConnectionStringBuilder(applicationConnectionString) { Username = management.Username, Password = management.Password };
        if (management.Passfile is { Length: > 0 } passfile)
        {
            builder.Passfile = passfile;
        }

        return builder.ConnectionString;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var source in Take())
        {
            await source.DisposeAsync();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var source in Take())
        {
            source.Dispose();
        }
    }

    private NpgsqlDataSource Source(string connectionString)
    {
        lock (_gate)
        {
            if (!_sources.TryGetValue(connectionString, out var source))
            {
                var builder = new NpgsqlDataSourceBuilder(connectionString);
                if (builder.ConnectionStringBuilder.MaxAutoPrepare == 0)
                {
                    builder.ConnectionStringBuilder.MaxAutoPrepare = 64;
                    builder.ConnectionStringBuilder.AutoPrepareMinUsages = 2;
                }

                source = builder.Build();
                _sources[connectionString] = source;
            }

            return source;
        }
    }

    private List<NpgsqlDataSource> Take()
    {
        lock (_gate)
        {
            var sources = _sources.Values.ToList();
            _sources.Clear();
            return sources;
        }
    }
}
