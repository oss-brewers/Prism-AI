using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>The tables a tenant's rows are in, as the erasure and the deletion check find them in the catalogue (C6.5).</summary>
public static class TenantTables
{
    /// <summary>
    /// The tables that hold a tenant's rows without the tenant policy: an API key is found before its tenant is known.
    /// The tables of messaging (the outbox, the inbox, the job queue) carry none either, and keep their records for their
    /// own retention.
    /// </summary>
    public static IReadOnlyList<string> WithoutPolicy { get; } = ["api_keys"];

    /// <summary>
    /// Every table of the current schema with a <c>tenant_id</c> column and the tenant isolation policy (or the
    /// workspace's, before C6.1), and those of <see cref="WithoutPolicy"/>: what an erasure must leave empty of the tenant.
    /// </summary>
    public const string Query = $"""
        SELECT DISTINCT c.relname, 'tenant_id'
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = current_schema() AND NOT c.relispartition AND c.relkind IN ('r', 'p')
          AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped)
          AND (EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname IN ('{PostgresDialect.TenantPolicy}', '{PostgresDialect.WorkspacePolicy}'))
               OR c.relname = ANY(@unpoliced))
        ORDER BY c.relname
        """;

    /// <summary>The tables of <see cref="Query"/>, with the parameter it needs.</summary>
    public static async Task<IReadOnlyList<string>> ListAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var tables = new List<string>();
        var command = new NpgsqlCommand(Query, connection);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("unpoliced", WithoutPolicy.ToArray());
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    tables.Add(reader.GetString(0));
                }
            }
        }

        return tables;
    }
}

/// <summary>
/// Removes an erased tenant's rows from the tables of one module (L09, section 9; C6.5): no cascade from a tenant's row
/// does it since the <c>workspaces</c> table went, so each module registers its tables, the referring ones first, and the
/// erasure runs the modules in <see cref="TenantErasure.ModuleOrder"/>. Rows go in batches, by <c>tenant_id</c>, in a
/// session that acts as the application in the tenant, so the policy confines every statement to that tenant's rows
/// as well. A table the schema does not have, or that has no <c>tenant_id</c>, is passed over; a table still referred to
/// is tried again after the module's others. It can run again: a second run removes nothing.
/// </summary>
/// <param name="module">The module, by its name in <see cref="TenantErasure.ModuleOrder"/>.</param>
/// <param name="tables">Its tables, the referring ones first.</param>
/// <param name="options">The connection and the application role; null in a host without a database, where it removes nothing.</param>
public sealed class TenantRowEraser(string module, IReadOnlyList<string> tables, PersistenceOptions? options) : ITenantDataEraser
{
    /// <summary>How many rows one statement removes.</summary>
    public const int BatchSize = 5000;

    private const string ExistingQuery = """
        SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = current_schema() AND c.relname = ANY(@tables) AND c.relkind IN ('r', 'p')
          AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped)
        """;

    /// <inheritdoc />
    public string Name => $"{module}.rows";

    /// <inheritdoc />
    public string Module => module;

    /// <inheritdoc />
    public TenantDataStore Store => TenantDataStore.Rows;

    /// <summary>The module's tables, the referring ones first.</summary>
    public IReadOnlyList<string> Tables => tables;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Rows of some tables are still referred to after every other table of the module is empty.</exception>
    public async Task<long> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        if (tenant.IsEmpty)
        {
            throw new ArgumentException("Name the tenant whose rows are removed.", nameof(tenant));
        }

        if (options is null || tables.Count == 0)
        {
            return 0;
        }

        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var existing = new HashSet<string>(StringComparer.Ordinal);
            var list = new NpgsqlCommand(ExistingQuery, connection);
            await using (list.ConfigureAwait(false))
            {
                list.Parameters.AddWithValue("tables", tables.ToArray());
                var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        existing.Add(reader.GetString(0));
                    }
                }
            }

            // From here on the session acts in the tenant, as the application, so the policy confines every delete to it.
#pragma warning disable CA2100 // The statement is the dialect's, with the role checked as an identifier; the tenant goes in a parameter.
            var scope = new NpgsqlCommand(PostgresDialect.Instance.SessionScope(options.ApplicationRole, "tenant", "scope"), connection);
#pragma warning restore CA2100
            await using (scope.ConfigureAwait(false))
            {
                scope.Parameters.AddWithValue("tenant", tenant.Value);
                scope.Parameters.AddWithValue("scope", string.Empty);
                await scope.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            long removed = 0;
            var left = tables.Where(existing.Contains).ToList();
            while (left.Count > 0)
            {
                var blocked = new List<string>();
                foreach (var table in left)
                {
                    try
                    {
                        removed += await DeleteAsync(connection, table, tenant, cancellationToken).ConfigureAwait(false);
                    }
                    catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                    {
                        blocked.Add(table);
                    }
                }

                if (blocked.Count == left.Count)
                {
                    throw new InvalidOperationException($"The rows of tenant {tenant} in {string.Join(", ", blocked)} are still referred to by rows of other tables.");
                }

                left = blocked;
            }

            return removed;
        }
    }

    // One table, a batch at a time, until a batch removes nothing.
    private static async Task<long> DeleteAsync(NpgsqlConnection connection, string table, TenantId tenant, CancellationToken cancellationToken)
    {
        var quoted = $"\"{SqlIdentifier.Require(table, nameof(table))}\"";
#pragma warning disable CA2100 // The table's name comes from the module's list and the catalogue, and is checked; the tenant goes in a parameter.
        var delete = new NpgsqlCommand(
            $"DELETE FROM {quoted} WHERE tenant_id = @tenant AND (tableoid, ctid) IN (SELECT tableoid, ctid FROM {quoted} WHERE tenant_id = @tenant LIMIT {BatchSize})",
            connection);
#pragma warning restore CA2100
        await using (delete.ConfigureAwait(false))
        {
            delete.Parameters.AddWithValue("tenant", tenant.Value);
            long removed = 0;
            int batch;
            do
            {
                batch = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                removed += batch;
            }
            while (batch > 0);
            return removed;
        }
    }
}

/// <summary>The registration of a module's <see cref="TenantRowEraser"/>.</summary>
public static class TenantRowEraserRegistration
{
    /// <summary>Registers the eraser of a module's rows, for its tables in the order given, the referring ones first.</summary>
    public static IServiceCollection AddTenantRowEraser(this IServiceCollection services, string module, params string[] tables)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentNullException.ThrowIfNull(tables);
        services.AddSingleton<ITenantDataEraser>(provider => new TenantRowEraser(module, tables, provider.GetService<PersistenceOptions>()));
        return services;
    }
}
