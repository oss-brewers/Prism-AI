using System.Data.Common;
using System.Globalization;

namespace Prism.Agents.Conformance.Isolation;

/// <summary>The shape of one table, read from a PostgreSQL catalogue.</summary>
/// <param name="Name">The table.</param>
/// <param name="HasTenantColumn">Whether it has a <c>tenant_id</c> column.</param>
/// <param name="TenantColumnNotNull">Whether that column is <c>NOT NULL</c>.</param>
/// <param name="TenantFirstInKey">Whether <c>tenant_id</c> is the first column of its primary key.</param>
/// <param name="RowSecurityEnabled">Whether row-level security is enabled.</param>
/// <param name="RowSecurityForced">Whether row-level security is forced, so that it holds for the table's owner too.</param>
/// <param name="PolicyCommands">The command of each policy (<c>SELECT</c>, <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c> or <c>ALL</c>), in order.</param>
public sealed record TableShape(string Name, bool HasTenantColumn, bool TenantColumnNotNull, bool TenantFirstInKey, bool RowSecurityEnabled, bool RowSecurityForced,
    IReadOnlyList<string> PolicyCommands);

/// <summary>Reads the catalogue of a PostgreSQL schema (design 09, section 4; WP-3.5): which tables carry a tenant first in their key, forced row-level
/// security and the four policies, and whether the connected role can bypass row-level security. It works on any open <see cref="DbConnection"/> to
/// PostgreSQL, so that the kit names no driver. Learnt from Prism Gateway's kit of the same name.</summary>
public static class SchemaInspector
{
    private static readonly string[] FourCommands = ["DELETE", "INSERT", "SELECT", "UPDATE"];

    /// <summary>The tables of a schema: ordinary and partitioned tables, not their partitions, which the runtime role is given no privilege on.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="schema">The schema.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The tables, by name.</returns>
    public static async Task<IReadOnlyList<TableShape>> InspectAsync(DbConnection connection, string schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.relname,
                EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped),
                coalesce((SELECT a.attnotnull FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped), false),
                coalesce((SELECT a.attname = 'tenant_id' FROM pg_index i JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = i.indkey[0]
                          WHERE i.indrelid = c.oid AND i.indisprimary), false),
                c.relrowsecurity, c.relforcerowsecurity,
                coalesce((SELECT string_agg(p.cmd, ',' ORDER BY p.cmd) FROM pg_policies p WHERE p.schemaname = n.nspname AND p.tablename = c.relname), '')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = $1 AND c.relkind IN ('r', 'p') AND NOT c.relispartition
            ORDER BY 1
            """;
        AddParameter(command, schema);
        var tables = new List<TableShape>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var commands = reader.GetString(6);
            tables.Add(new TableShape(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5),
                commands.Length == 0 ? [] : commands.Split(',')));
        }

        return tables;
    }

    /// <summary>What is wrong with the tenant-owned tables, each problem a sentence that names the table; empty when every table is guarded.</summary>
    /// <param name="tables">The tables, from <see cref="InspectAsync"/>.</param>
    /// <param name="globalTables">Tables that no tenant owns, such as <c>schema_info</c>; they must have no <c>tenant_id</c>.</param>
    /// <returns>The problems.</returns>
    public static IReadOnlyList<string> FindProblems(IEnumerable<TableShape> tables, IEnumerable<string> globalTables) =>
        FindProblems(tables, new TenancySchema(string.Empty, [.. globalTables ?? []]));

    /// <summary>What is wrong with the tenant-owned tables of a schema, held to what the schema requires of them (<see cref="TenancySchema.TenantLeadsKey"/>,
    /// <see cref="TenancySchema.TenantRequired"/>); each problem a sentence that names the table; empty when every table is guarded.</summary>
    /// <param name="tables">The tables, from <see cref="InspectAsync"/>.</param>
    /// <param name="schema">The schema, its global tables and its rules.</param>
    /// <returns>The problems.</returns>
    public static IReadOnlyList<string> FindProblems(IEnumerable<TableShape> tables, TenancySchema schema)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(schema);
        var global = new HashSet<string>(schema.GlobalTables ?? [], StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var table in tables)
        {
            if (global.Contains(table.Name))
            {
                if (table.HasTenantColumn)
                {
                    problems.Add($"{table.Name}: is listed as global, and has a tenant_id column");
                }

                continue;
            }

            if (!table.HasTenantColumn || (schema.TenantRequired && !table.TenantColumnNotNull))
            {
                problems.Add(schema.TenantRequired ? $"{table.Name}: has no tenant_id that is not null" : $"{table.Name}: has no tenant_id");
            }

            if (schema.TenantLeadsKey && !table.TenantFirstInKey)
            {
                problems.Add($"{table.Name}: tenant_id is not the first column of its primary key");
            }

            if (!table.RowSecurityEnabled)
            {
                problems.Add($"{table.Name}: row-level security is not enabled");
            }

            if (!table.RowSecurityForced)
            {
                problems.Add($"{table.Name}: row-level security is not forced");
            }

            if (!table.PolicyCommands.Order(StringComparer.Ordinal).SequenceEqual(FourCommands))
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{table.Name}: has {table.PolicyCommands.Count} policies ({string.Join(", ", table.PolicyCommands)}), not one each for SELECT, INSERT, UPDATE and DELETE"));
            }
        }

        return problems;
    }

    /// <summary>Whether the connected role can bypass row-level security: it has <c>BYPASSRLS</c> or is a superuser.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>True when it can.</returns>
    public static async Task<bool> CanBypassRowSecurityAsync(DbConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT rolbypassrls OR rolsuper FROM pg_roles WHERE rolname = current_user";
        return await command.ExecuteScalarAsync(ct) is true;
    }

    internal static void AddParameter(DbCommand command, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
