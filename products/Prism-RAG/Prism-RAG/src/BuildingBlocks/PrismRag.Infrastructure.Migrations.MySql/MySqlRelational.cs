using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.MySql;

/// <summary>Points the contexts of the product at MySQL (the relational tier 2, WP-10.3).</summary>
public static class MySqlRelational
{
    /// <summary>The server version the provider writes SQL for: MySQL 8.4, the long-term release. Fixed, so that nothing connects to learn it.</summary>
    public static ServerVersion ServerVersion { get; } = new MySqlServerVersion(new Version(8, 4, 0));

    /// <summary>
    /// The connection string as the platform needs it: user variables allowed, which the workspace guard's session
    /// settings are (<see cref="MySqlDialect.SessionScope"/>), and GUIDs as their 36 characters, which the triggers compare
    /// with those settings.
    /// </summary>
    public static string ConnectionString(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new MySqlConnectionStringBuilder(connectionString) { AllowUserVariables = true, GuidFormat = MySqlGuidFormat.Char36 }.ConnectionString;
    }

    /// <summary>
    /// Points options at MySQL the way every context of the product is: the module's history table, the migrations
    /// assembly when one is given, the model adapted to MySQL (<see cref="MySqlModelCustomizer"/>), and the row version
    /// the database does not keep (<see cref="MySqlRowVersionInterceptor"/>).
    /// </summary>
    public static DbContextOptionsBuilder UsePrismRagMySql<TContext>(this DbContextOptionsBuilder options, string connectionString, string? migrationsAssembly = null)
        where TContext : PrismRagDbContext
    {
        ArgumentNullException.ThrowIfNull(options);
        return options
            .UseMySql(ConnectionString(connectionString), ServerVersion, mysql =>
            {
                mysql.MigrationsHistoryTable(PersistenceServiceCollectionExtensions.HistoryTableOf(typeof(TContext)));
                if (migrationsAssembly is not null)
                {
                    mysql.MigrationsAssembly(migrationsAssembly);
                }
            })
            .ReplaceService<IModelCustomizer, MySqlModelCustomizer>()
            .AddInterceptors(MySqlRowVersionInterceptor.Instance);
    }

    /// <summary>The options of a context on MySQL, with this assembly's migrations and any interceptors the caller adds.</summary>
    public static DbContextOptions<TContext> OptionsFor<TContext>(string connectionString, params IInterceptor[] interceptors)
        where TContext : PrismRagDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>().UsePrismRagMySql<TContext>(connectionString, MigrationsAssembly.Name);
        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return (DbContextOptions<TContext>)builder.Options;
    }
}

/// <summary>
/// Keeps the row version of every entity on MySQL, which has no system column that changes with each update: the
/// shadow property <c>xmin</c> is stored as <c>row_version</c>, starts at 1, and every save that changes a row raises it
/// by one, compared with the value read (<see cref="ConcurrencyToken"/>). A change of a JSON document raises its owner's.
/// </summary>
public sealed class MySqlRowVersionInterceptor : SaveChangesInterceptor
{
    /// <summary>The one instance; the interceptor has no state.</summary>
    public static MySqlRowVersionInterceptor Instance { get; } = new();

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Raise(eventData?.Context);
        return base.SavingChanges(eventData!, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Raise(eventData?.Context);
        return base.SavingChangesAsync(eventData!, result, cancellationToken);
    }

    private static void Raise(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        var raised = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var entry in context.ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var root = entry;
            while (root.Metadata.IsOwned() && OwnerOf(context, root) is { } owner)
            {
                root = owner;
            }

            if (root.Metadata.FindProperty(ConcurrencyToken.PropertyName) is null || !raised.Add(root.Entity))
            {
                continue;
            }

            var version = root.Property(ConcurrencyToken.PropertyName);
            if (root.State == EntityState.Added)
            {
                version.CurrentValue = 1u;
            }
            else if (root.State is EntityState.Modified or EntityState.Unchanged)
            {
                version.CurrentValue = (uint)version.OriginalValue! + 1;
            }
        }
    }

    private static EntityEntry? OwnerOf(DbContext context, EntityEntry owned)
    {
        if (owned.Metadata.FindOwnership() is not { PrincipalToDependent: { } navigation } ownership)
        {
            return null;
        }

        var getter = navigation.GetGetter();
        return context.ChangeTracker.Entries()
            .FirstOrDefault(candidate => candidate.Metadata == ownership.PrincipalEntityType
                && (ReferenceEquals(getter.GetClrValueUsingContainingEntity(candidate.Entity), owned.Entity)
                    || (getter.GetClrValueUsingContainingEntity(candidate.Entity) is System.Collections.IEnumerable items && items.Cast<object>().Any(item => ReferenceEquals(item, owned.Entity)))));
    }
}

/// <summary>Reads <c>schema_info</c> on MySQL.</summary>
/// <param name="connectionString">The database.</param>
public sealed class MySqlSchemaInfoReader(string connectionString) : ISchemaInfoReader
{
    // ER_NO_SUCH_TABLE: a database the migrator has never run against.
    private const int NoSuchTable = 1146;

    /// <inheritdoc />
    public async Task<SchemaVersion?> ReadAsync(string component, CancellationToken cancellationToken)
    {
        var connection = new MySqlConnection(MySqlRelational.ConnectionString(connectionString));
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new MySqlCommand("SELECT version FROM schema_info WHERE component = @component", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("@component", component);
                try
                {
                    return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string text && SchemaVersion.TryParse(text, out var version)
                        ? version
                        : null;
                }
                catch (MySqlException exception) when (exception.Number == NoSuchTable)
                {
                    return null;
                }
            }
        }
    }
}
