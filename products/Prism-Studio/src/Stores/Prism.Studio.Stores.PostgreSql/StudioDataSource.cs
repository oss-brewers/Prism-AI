using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The settings and the role of tenancy (L02, section 2): the names Prism-Agents proposes for the suite, in one place.</summary>
public static class TenancySettings
{
    /// <summary>The setting that holds the transaction's workspace.</summary>
    public const string Tenant = "prism.tenant_id";

    /// <summary>The setting that marks a system scope.</summary>
    public const string SystemScope = "prism.system_scope";

    /// <summary>The application role: owns no table and is not a superuser, so forced row-level security applies to it.</summary>
    public const string ApplicationRole = "prism_studio_app";
}

/// <summary>Studio's access to PostgreSQL: the host's data source, and transactions that carry the ambient workspace (L02, section 2). Every
/// transaction it opens sets the tenant, or the system scope, as its first statement, with <c>set_config(…, true)</c>, which is local to the
/// transaction: a pooled connection is never returned with a tenant set.</summary>
public sealed class StudioDataSource(NpgsqlDataSource dataSource)
{
    /// <summary>The underlying data source.</summary>
    public NpgsqlDataSource Inner { get; } = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <summary>Opens a transaction for the ambient scope: the workspace of <see cref="WorkspaceScope"/>, or every workspace in a system
    /// scope. Outside both, the transaction has no tenant, and row-level security shows it nothing that a workspace owns.</summary>
    public ValueTask<StudioTransaction> BeginAsync(CancellationToken ct) =>
        BeginCoreAsync(WorkspaceScope.CurrentWorkspace?.Value, WorkspaceScope.IsSystem, ct);

    /// <summary>Opens a transaction for one workspace named by the caller, whatever the ambient scope: for a reader that is handed the
    /// workspace with each call, as the runtime's artefact reader is by the components.</summary>
    public ValueTask<StudioTransaction> BeginForAsync(WorkspaceId workspace, CancellationToken ct)
    {
        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A workspace is required.", nameof(workspace));
        }

        return BeginCoreAsync(workspace.Value, system: false, ct);
    }

    /// <summary>A transaction that sees every workspace, for the infrastructure's own tables (the job queue's leases, the outbox's delivery),
    /// whose polls would flood the audit trail if each opened an audited system scope. Only this assembly uses it.</summary>
    internal ValueTask<StudioTransaction> BeginInfrastructureAsync(CancellationToken ct) => BeginCoreAsync(null, system: true, ct);

    private async ValueTask<StudioTransaction> BeginCoreAsync(string? workspace, bool system, CancellationToken ct)
    {
        var connection = await Inner.OpenConnectionAsync(ct);
        try
        {
            var transaction = await connection.BeginTransactionAsync(ct);
            await using (var set = new NpgsqlCommand("SELECT set_config(@tenant, @workspace, true), set_config(@system, @on, true)", connection, transaction))
            {
                set.Parameters.AddWithValue("tenant", TenancySettings.Tenant);
                set.Parameters.AddWithValue("workspace", workspace ?? string.Empty);
                set.Parameters.AddWithValue("system", TenancySettings.SystemScope);
                set.Parameters.AddWithValue("on", system ? "on" : string.Empty);
                await set.ExecuteNonQueryAsync(ct);
            }

            return new StudioTransaction(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

/// <summary>An open transaction with its tenant set. Commit it, or dispose it to roll back; disposing returns the connection to the pool.</summary>
public sealed class StudioTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
{
    /// <summary>The connection.</summary>
    public NpgsqlConnection Connection { get; } = connection;

    /// <summary>The transaction.</summary>
    public NpgsqlTransaction Transaction { get; } = transaction;

    /// <summary>A command in this transaction.</summary>
    public NpgsqlCommand Command(string sql) => new(sql, Connection, Transaction);

    /// <summary>Commits.</summary>
    public Task CommitAsync(CancellationToken ct) => Transaction.CommitAsync(ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
    }
}
