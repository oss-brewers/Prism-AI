using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>
/// An entity that belongs to a workspace. Its table has a <c>workspace_id</c> column, every query of it sees
/// the current workspace's rows only, and the database's row-level security policy enforces the same.
/// </summary>
public interface IWorkspaceOwned
{
    /// <summary>The workspace the entity belongs to. Stamped on insert from the current scope.</summary>
    WorkspaceId WorkspaceId { get; }
}

/// <summary>The query filter that restricts every workspace-owned entity to the current workspace.</summary>
public static class WorkspaceFilter
{
    /// <summary>The filter's key, the name under which it can be ignored, which only <see cref="AcrossWorkspaces"/> does.</summary>
    public const string Key = "workspace";

    /// <summary>
    /// Adds the filter <c>entity.WorkspaceId == context.WorkspaceFilterValue</c> to every workspace-owned entity
    /// type. The context in the expression is replaced by the context running the query, so each query sees the
    /// workspace current at the time it runs. Outside a scope the value matches no row.
    /// </summary>
    public static void Apply(ModelBuilder modelBuilder, PrismRagDbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(type => !type.IsOwned() && typeof(IWorkspaceOwned).IsAssignableFrom(type.ClrType)).ToList())
        {
            var entity = Expression.Parameter(entityType.ClrType, "entity");
            var body = Expression.Equal(
                Expression.Property(entity, nameof(IWorkspaceOwned.WorkspaceId)),
                Expression.Property(Expression.Constant(context), nameof(PrismRagDbContext.WorkspaceFilterValue)));
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(Key, Expression.Lambda(body, entity));
        }
    }

    /// <summary>
    /// Lets a query see the rows of every workspace. Only inside a system scope: anywhere else it throws, and
    /// EF Core's own way of ignoring filters is a banned API, so this is the one way across.
    /// </summary>
    /// <exception cref="InvalidOperationException">No system scope is open.</exception>
    public static IQueryable<TEntity> AcrossWorkspaces<TEntity>(this IQueryable<TEntity> query)
        where TEntity : class, IWorkspaceOwned
    {
        ArgumentNullException.ThrowIfNull(query);
        return WorkspaceScope.IsSystem
            ? query.IgnoreQueryFilters([Key])
            : throw new InvalidOperationException("A query sees one workspace's rows unless a system scope is open. Open one with SystemScope.Begin(reason).");
    }
}

/// <summary>
/// Stamps the current workspace on every workspace-owned entity that is inserted without one, and refuses to
/// save an entity of another workspace (design document 02, section 7). In a system scope an entity may
/// belong to any workspace, but it must say which.
/// </summary>
public sealed class WorkspaceStampInterceptor : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Check(eventData?.Context);
        return base.SavingChanges(eventData!, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(eventData?.Context);
        return base.SavingChangesAsync(eventData!, result, cancellationToken);
    }

    private static void Check(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var current = WorkspaceScope.CurrentWorkspace;
        var system = WorkspaceScope.IsSystem;
        foreach (var entry in context.ChangeTracker.Entries<IWorkspaceOwned>().Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var property = entry.Property(nameof(IWorkspaceOwned.WorkspaceId));
            var own = (WorkspaceId)property.CurrentValue!;
            if (entry.State == EntityState.Added && own.IsEmpty)
            {
                property.CurrentValue = current ?? throw Refused(entry.Metadata.DisplayName(), "no workspace scope is open, so the entity has no workspace");
                continue;
            }

            if (!system && own != current)
            {
                throw Refused(entry.Metadata.DisplayName(), current is null
                    ? $"it belongs to workspace {own} and no workspace scope is open"
                    : $"it belongs to workspace {own} and the current workspace is {current}");
            }
        }
    }

    private static InvalidOperationException Refused(string entity, string why) =>
        new($"A {entity} cannot be saved: {why}. Work writes only the current workspace's rows; crossing workspaces needs a system scope.");
}

/// <summary>
/// Puts every connection a host opens under the database's row-level security: it takes the application
/// role, which owns no table and so cannot get past the policies, and sets the session's workspace and scope
/// from the ambient <see cref="WorkspaceScope"/>. EF Core opens a connection for each operation, so each
/// operation runs with the scope current when it starts. On MySQL, which has no row-level security, the same
/// settings are the user variables the workspace guard triggers compare written rows with (<see cref="MySqlDialect"/>).
/// </summary>
/// <param name="options">Which role to take; none when <see cref="PersistenceOptions.ApplicationRole"/> is empty.</param>
/// <param name="availability">
/// Whether the database answers: while it is known not to, an open fails at once (<see cref="DatabaseUnavailableException"/>)
/// instead of waiting for the session statement's timeout (D-R1-03).
/// </param>
public sealed class RlsConnectionInterceptor(PersistenceOptions options, DatabaseAvailability? availability = null) : DbConnectionInterceptor
{
    /// <summary>
    /// How long the session statement, a <c>set_config</c> the database answers at once, may take. A server that accepts the
    /// connection and does not answer, as a paused one does, fails the open within it rather than the driver's 30 seconds.
    /// </summary>
    public const int SessionStatementTimeoutSeconds = 5;

    /// <inheritdoc />
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        availability?.ThrowIfUnavailable();
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        availability?.ThrowIfUnavailable();
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = SessionCommand(connection);
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var command = SessionCommand(connection);
        await using (command.ConfigureAwait(false))
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private DbCommand SessionCommand(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandTimeout = SessionStatementTimeoutSeconds;
        command.CommandText = RelationalDialects.For(options.Provider).SessionScope(options.ApplicationRole, "workspace", "scope");
        AddParameter(command, "workspace", WorkspaceScope.CurrentWorkspace?.Value.ToString() ?? string.Empty);
        AddParameter(command, "scope", WorkspaceScope.IsSystem ? PostgresDialect.SystemScopeValue : string.Empty);
        return command;
    }

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
