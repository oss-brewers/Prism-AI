using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>Where the database is.</summary>
public sealed class PersistenceOptions
{
    /// <summary>The name of the connection string, under <c>ConnectionStrings</c>. The application model gives it this name.</summary>
    public const string ConnectionStringName = "prismrag";

    /// <summary>The setting that chooses the relational provider: <c>Postgres</c>, the default, or <c>MySql</c> (tier 2).</summary>
    public const string ProviderSetting = "PrismRag:Database:Provider";

    /// <summary>The connection string of the database.</summary>
    public required string ConnectionString { get; init; }

    /// <summary>The database the connection string points at (design document 02, section 10). PostgreSQL unless a deployment chooses MySQL.</summary>
    public RelationalProvider Provider { get; init; } = RelationalProvider.Postgres;

    /// <summary>
    /// The role a host takes on every connection, so that the row-level security policies apply to it
    /// (design document 02, section 7). The login of the connection string must be a member of it. Empty to take none,
    /// when the login is the application role itself.
    /// </summary>
    public string? ApplicationRole { get; init; } = DatabaseRoles.Application;
}

/// <summary>An interceptor that one module adds to its own context, after the ones every context has.</summary>
/// <typeparam name="TContext">The module's context.</typeparam>
#pragma warning disable CA1040 // A marker: it says which context the interceptor belongs to, and has nothing to add.
public interface IModuleInterceptor<TContext> : IInterceptor
    where TContext : PrismRagDbContext
{
}
#pragma warning restore CA1040

/// <summary>Registers persistence.</summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the database: the options, the interceptors, the dialect, the infrastructure context and, for a host,
    /// the schema version guard and the database's readiness check (<see cref="RelationalStoreHealthCheck"/>). Does nothing and returns false when no connection string named
    /// <see cref="PersistenceOptions.ConnectionStringName"/> is configured, so that a host can still start
    /// without a database while no module needs one.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration that may hold the connection string.</param>
    /// <param name="checkSchemaVersion">Whether this is a host, which refuses to start against a schema it cannot run against and reports the database in its readiness. The migrator says no.</param>
    public static bool AddPrismRagPersistence(this IServiceCollection services, IConfiguration configuration, bool checkSchemaVersion = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        var provider = ProviderOf(configuration);
        if (provider != RelationalProvider.Postgres && checkSchemaVersion)
        {
            // The schema, the migrator and the tenancy enforcement exist for MySQL; the services that write SQL by hand
            // (the queue, the outbox's notifications, partitions, retention and others) speak PostgreSQL only, so a host
            // refuses to start rather than fail on its first such statement (WP-10.3, design document 02, section 10).
            throw new InvalidOperationException(
                $"{PersistenceOptions.ProviderSetting} is {provider}: this release migrates a {provider} database (the migrator), but the API host and the worker run against PostgreSQL only. "
                + "Set it to Postgres, or leave it unset.");
        }

        // A host waits a few seconds, not the driver's 15, for a connection to a server that accepts and does not answer.
        var hostConnectionString = checkSchemaVersion && provider == RelationalProvider.Postgres ? WithConnectTimeout(connectionString) : connectionString;
        services.TryAddSingleton(new PersistenceOptions { ConnectionString = hostConnectionString, Provider = provider });
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICurrentActor, SystemActor>();
        services.TryAddSingleton(RelationalDialects.For(provider));
        services.TryAddSingleton<AuditingInterceptor>();
        services.TryAddSingleton<WorkspaceStampInterceptor>();
        services.TryAddSingleton<DatabaseAvailability>();
        services.TryAddSingleton<RlsConnectionInterceptor>();
        services.TryAddSingleton<OutboxInterceptor>();
        services.TryAddSingleton<IJobScheduler, JobScheduler>();
        services.TryAddSingleton<ISchemaInfoReader, PostgresSchemaInfoReader>();
        services.AddModuleDbContext<InfrastructureDbContext>();

        if (checkSchemaVersion)
        {
            services.TryAddSingleton<SchemaVersionGuard>();
            services.AddHostedService(provider => provider.GetRequiredService<SchemaVersionGuard>());

            // A host's readiness reflects the relational store, its required dependency (NFR-AVAIL-008); liveness does not.
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(RelationalStoreHealthCheck)))
            {
                services.AddSingleton<RelationalStoreHealthCheck>();
                services.AddHealthChecks().AddCheck<RelationalStoreHealthCheck>(RelationalStoreHealthCheck.Name, HealthStatus.Unhealthy);
            }
        }

        return true;
    }

    /// <summary>The provider the configuration chooses with <see cref="PersistenceOptions.ProviderSetting"/>; PostgreSQL when it says none.</summary>
    /// <exception cref="InvalidOperationException">The setting names no provider.</exception>
    public static RelationalProvider ProviderOf(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        try
        {
            return RelationalDialects.Parse(configuration[PersistenceOptions.ProviderSetting]);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException($"{PersistenceOptions.ProviderSetting}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Registers a module's context on the configured database, with the module's history table, the naming
    /// convention, the auditing, workspace, row-level security and outbox interceptors, the module's own
    /// (<see cref="IModuleInterceptor{TContext}"/>), and the unit of work over it.
    /// </summary>
    /// <param name="services">The service collection, on which <see cref="AddPrismRagPersistence"/> has registered the options.</param>
    /// <param name="migrationsAssembly">The assembly that holds the migrations. Only the migrator needs it.</param>
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string? migrationsAssembly = null)
        where TContext : PrismRagDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDbContext<TContext>((provider, options) =>
            options.UsePrismRagPostgres<TContext>(provider.GetRequiredService<PersistenceOptions>().ConnectionString, migrationsAssembly)
                .AddInterceptors(Interceptors<TContext>(provider)));
        services.TryAddScoped<UnitOfWork<TContext>>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUnitOfWork, UnitOfWork<TContext>>(provider => provider.GetRequiredService<UnitOfWork<TContext>>()));
        return services;
    }

    private static IEnumerable<IInterceptor> Interceptors<TContext>(IServiceProvider provider)
        where TContext : PrismRagDbContext
    {
        yield return provider.GetRequiredService<AuditingInterceptor>();
        yield return provider.GetRequiredService<WorkspaceStampInterceptor>();
        yield return provider.GetRequiredService<RlsConnectionInterceptor>();

        // The migrator registers contexts without the outbox: it saves no aggregates.
        if (provider.GetService<OutboxInterceptor>() is { } outbox)
        {
            yield return outbox;
        }

        foreach (var own in provider.GetServices<IModuleInterceptor<TContext>>())
        {
            yield return own;
        }
    }

    /// <summary>
    /// Points options at PostgreSQL the way every context of the product is: the module's history table, and
    /// the migrations assembly when one is given.
    /// </summary>
    public static DbContextOptionsBuilder UsePrismRagPostgres<TContext>(this DbContextOptionsBuilder options, string connectionString, string? migrationsAssembly = null)
        where TContext : PrismRagDbContext
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return options.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.MigrationsHistoryTable(HistoryTableOf(typeof(TContext)));
            if (migrationsAssembly is not null)
            {
                npgsql.MigrationsAssembly(migrationsAssembly);
            }
        });
    }

    /// <summary>
    /// How long a host waits to open a connection to PostgreSQL when its connection string does not say: a server that
    /// accepts the connection and does not answer, as a paused one does, fails the open within it (D-R1-03).
    /// </summary>
    public const int HostConnectTimeoutSeconds = 5;

    // The name Npgsql reads the connect timeout under; a connection string is read without regard to case.
    private static readonly string[] _connectTimeoutKeys = ["Timeout"];

    /// <summary>The connection string with <c>Timeout</c> set to <see cref="HostConnectTimeoutSeconds"/>, unless it sets one itself.</summary>
    public static string WithConnectTimeout(string connectionString)
    {
        var parts = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        if (_connectTimeoutKeys.Any(parts.ContainsKey))
        {
            return connectionString;
        }

        // Appended, so that the rest of the string stays as it was given.
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{connectionString.TrimEnd().TrimEnd(';')};Timeout={HostConnectTimeoutSeconds}");
    }

    /// <summary>The history table of a context type: its module's, or the one of the context's own name.</summary>
    public static string HistoryTableOf(Type contextType)
    {
        ArgumentNullException.ThrowIfNull(contextType);
        for (var type = contextType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ModuleDbContext<>))
            {
                var module = type.GetGenericArguments()[0];
                var name = (string)module.GetProperty(nameof(IPersistenceModule.Name), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                return MigrationsHistory.TableFor(name);
            }
        }

        throw new ArgumentException($"{contextType.Name} is not the context of a module.", nameof(contextType));
    }
}
