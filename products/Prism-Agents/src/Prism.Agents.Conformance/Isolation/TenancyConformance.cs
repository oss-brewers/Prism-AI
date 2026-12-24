using System.Data.Common;
using System.Globalization;
using AwesomeAssertions;
using Xunit;

namespace Prism.Agents.Conformance.Isolation;

/// <summary>The schema a run of <see cref="TenancyConformance"/> attacks, and what it knows of it: its name and the tables no tenant owns. Every
/// other table of the schema is held to be tenant-owned, so that a table added without its guards fails the suite.</summary>
/// <param name="Name">The schema, such as <c>prism_agents</c> or <c>prism_workflow</c>.</param>
/// <param name="GlobalTables">The tables that hold no tenant's data.</param>
public sealed record TenancySchema(string Name, IReadOnlyCollection<string> GlobalTables)
{
    /// <summary>Whether every tenant-owned table must have <c>tenant_id</c> first in its primary key (design 02, section 5, for <c>prism_agents</c>).
    /// A schema whose keys are its records' own identifiers, as Prism AI Workflow's are, sets it false: the policies still isolate the rows.</summary>
    public bool TenantLeadsKey { get; init; } = true;

    /// <summary>Whether every tenant-owned table must have a <c>tenant_id</c> that is not null. A schema with tables whose rows may belong to no
    /// tenant, as Prism AI Workflow's host-level listeners and cache entries do, sets it false; a row of no tenant is then out of every tenant's
    /// reach for writing, which the cases still check.</summary>
    public bool TenantRequired { get; init; } = true;

    /// <summary>The scope across tenants that the schema's select policy admits (<c>management</c> for <c>prism_agents</c>); null for a schema
    /// that has none.</summary>
    public string? CrossTenantScope { get; init; } = "management";

    /// <summary>Whether the scope across tenants may also write, as the system scope of Prism AI Workflow's schema does for the dispatcher's
    /// claim, the sweepers and erasure (design 02, section 7). The case of the scope then checks that it reads both tenants and nothing else.</summary>
    public bool CrossTenantScopeWrites { get; init; }

    /// <summary>The role for which alone the database honours the scope across tenants (<c>prism_agents_management</c> for <c>prism_agents</c>;
    /// WP-9.4, R-25): the suite then reads across tenants through <see cref="TenancyConformance.OpenCrossTenantConnectionAsync"/>, and checks that
    /// the runtime role, even when it sets the scope itself, reads no other tenant's rows. Null for a schema that honours the scope for the runtime
    /// role, as Prism AI Workflow's does for its dispatcher.</summary>
    public string? CrossTenantScopeRole { get; init; }
}

/// <summary>Two tenants whose rows the database half of <c>TCK-TENANCY</c> finds in every tenant-owned table.</summary>
/// <param name="TenantA">The tenant whose setting the suite uses.</param>
/// <param name="TenantB">The tenant whose rows must stay out of reach.</param>
public sealed record SeededTenants(string TenantA, string TenantB);

/// <summary><c>TCK-TENANCY</c>, the database half (design 09, section 4; TEN-4, TEN-11; WP-3.5): against every table of a schema, under the runtime
/// role, a statement with tenant A's setting reaches only A's rows, with or without a correct <c>WHERE</c> clause; one with no setting reaches
/// nothing; an insert for another tenant fails, and an update or a delete of another tenant's rows changes nothing; a scope across tenants reads and
/// does not write, and where the schema reads across tenants as a role of its own, the runtime role that sets the scope itself reads no other
/// tenant's rows (WP-9.4, R-25); every tenant-owned table has the tenant first in its key, row-level security forced and four policies; and the role
/// can neither bypass row-level security nor change the schema. Parameterised by the schema, so that WP-4.12 runs it on <c>prism_workflow</c>. Derive one class,
/// seed two tenants with a row in every table, and supply a connection of the runtime role.</summary>
[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public abstract class TenancyConformance
{
    private const string InsufficientPrivilege = "42501";
    private SeededTenants? _seed;

    /// <summary>The schema under attack.</summary>
    protected abstract TenancySchema Schema { get; }

    /// <summary>Seeds two tenants with a row of each in every tenant-owned table of the schema, through the adapter's stores where they write the
    /// table, and otherwise as the adapter's own code would. Called once per instance.</summary>
    /// <param name="ct">Cancels the seed.</param>
    /// <returns>The two tenants.</returns>
    protected abstract ValueTask<SeededTenants> SeedAsync(CancellationToken ct);

    /// <summary>Opens a connection of the runtime role to the seeded database.</summary>
    /// <param name="ct">Cancels the opening.</param>
    /// <returns>The open connection.</returns>
    protected abstract ValueTask<DbConnection> OpenRuntimeConnectionAsync(CancellationToken ct);

    /// <summary>Opens a connection of the role that reads across tenants (<see cref="TenancySchema.CrossTenantScopeRole"/>) to the seeded database;
    /// the runtime role's when the schema names no such role. A suite whose schema names one overrides it.</summary>
    /// <param name="ct">Cancels the opening.</param>
    /// <returns>The open connection.</returns>
    protected virtual ValueTask<DbConnection> OpenCrossTenantConnectionAsync(CancellationToken ct) => Schema.CrossTenantScopeRole is { } role
        ? throw new NotSupportedException($"The schema {Schema.Name} reads across tenants as {role}: override OpenCrossTenantConnectionAsync to open a login of it.")
        : OpenRuntimeConnectionAsync(ct);

    /// <summary>Sets the tenant of the transaction, as the adapter's sessions do.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task.</returns>
    protected virtual Task SetTenantAsync(DbConnection connection, DbTransaction transaction, string tenant, CancellationToken ct) =>
        SetAsync(connection, transaction, "prism.tenant_id", tenant, ct);

    /// <summary>Sets a scope across tenants for the transaction, as the management reader's sessions do.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="scope">The scope: <c>management</c> or <c>system</c>.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task.</returns>
    protected virtual Task SetScopeAsync(DbConnection connection, DbTransaction transaction, string scope, CancellationToken ct) =>
        SetAsync(connection, transaction, "prism.scope", scope, ct);

    /// <summary>Every tenant-owned table answers a <c>SELECT</c> without a <c>WHERE</c> clause with the rows of the transaction's tenant only, and the
    /// seed put rows of both tenants in each.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_select_without_a_where_clause_returns_only_the_tenants_own_rows_on_every_table()
    {
        var seed = await SeededAsync();
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        foreach (var table in await TenantTablesAsync(connection))
        {
            (await TenantsSeenAsync(connection, table, seed.TenantA)).Should().Equal([seed.TenantA], $"tenant A's transaction reads only A's rows of {table}");
            (await TenantsSeenAsync(connection, table, seed.TenantB)).Should().Equal([seed.TenantB], $"the seed put B's rows in {table}, and B's transaction reads only those");
        }
    }

    /// <summary>With tenant A's setting, a statement that names tenant B in its <c>WHERE</c> clause reads nothing of B, an insert of a row for B
    /// fails, and an update or a delete of B's rows, or a move of A's rows to B, fails or changes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task With_one_tenants_setting_the_other_tenants_rows_cannot_be_read_written_or_deleted()
    {
        var seed = await SeededAsync();
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        foreach (var table in await TenantTablesAsync(connection))
        {
            var row = await ReadRowAsync(connection, table, seed.TenantA);
            row.Should().NotBeNull($"the seed put A's rows in {table}");
            (await TryAsync(connection, Tenant(seed.TenantA), ($"SELECT count(*) FROM {Qualified(table)} WHERE tenant_id = $1", [seed.TenantB]), scalar: true)).Rows
                .Should().Be(0, $"A's transaction reads none of B's rows of {table}, even when it asks for them");
            (await TryAsync(connection, Tenant(seed.TenantA), InsertCopy(table, row!, seed.TenantB))).Refusal.Should().Be(InsufficientPrivilege,
                $"an insert of B's row into {table} under A's setting is refused");
            ((await TryAsync(connection, Tenant(seed.TenantA), ($"UPDATE {Qualified(table)} SET tenant_id = tenant_id WHERE tenant_id = $1", [seed.TenantB]))).Rows ?? 0)
                .Should().Be(0, $"an update of B's rows of {table} under A's setting fails or changes nothing");
            ((await TryAsync(connection, Tenant(seed.TenantA), ($"DELETE FROM {Qualified(table)} WHERE tenant_id = $1", [seed.TenantB]))).Rows ?? 0)
                .Should().Be(0, $"a delete of B's rows of {table} under A's setting fails or changes nothing");
            var moved = await TryAsync(connection, Tenant(seed.TenantA), ($"UPDATE {Qualified(table)} SET tenant_id = $1 WHERE tenant_id = $2", [seed.TenantB, seed.TenantA]));
            (moved.Rows ?? 0).Should().Be(0, $"moving A's rows of {table} to B fails");
        }
    }

    /// <summary>With no setting, a <c>SELECT</c> returns nothing and an insert fails, on every table.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task With_no_setting_nothing_is_returned_and_nothing_is_written()
    {
        var seed = await SeededAsync();
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        foreach (var table in await TenantTablesAsync(connection))
        {
            var row = await ReadRowAsync(connection, table, seed.TenantA);
            row.Should().NotBeNull($"the seed put A's rows in {table}");
            (await TryAsync(connection, null, ($"SELECT count(*) FROM {Qualified(table)}", []), scalar: true)).Rows.Should().Be(0, $"{table} shows no row without a setting");
            (await TryAsync(connection, null, InsertCopy(table, row!, "tck-no-setting"))).Refusal.Should().Be(InsufficientPrivilege,
                $"an insert into {table} without a setting is refused");
            ((await TryAsync(connection, null, ($"DELETE FROM {Qualified(table)}", []))).Rows ?? 0).Should().Be(0, $"a delete from {table} without a setting removes nothing");
        }
    }

    /// <summary>A scope across tenants reads both tenants' rows and writes nothing: an update or a delete under the scope alone changes no row, and an
    /// insert fails (design 02, section 7). Where the schema reads across tenants as a role of its own, the case connects as that role, reads the
    /// tables it is granted (at least one), and passes a table it is refused, since least privilege is the point.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_scope_across_tenants_reads_and_does_not_write()
    {
        var seed = await SeededAsync();
        await using var connection = await OpenCrossTenantConnectionAsync(Ct);
        // xUnit v3 reports a test whose exception message starts with this token as skipped, with the rest as the reason.
        var scope = Schema.CrossTenantScope ?? throw new InvalidOperationException($"$XunitDynamicSkip$the schema {Schema.Name} has no scope across tenants");

        var read = 0;
        foreach (var table in await TenantTablesAsync(connection))
        {
            var seen = await TryAsync(connection, Scope(scope), ($"SELECT count(DISTINCT tenant_id) FROM {Qualified(table)} WHERE tenant_id IN ($1, $2)", [seed.TenantA, seed.TenantB]), scalar: true);
            if (Schema.CrossTenantScopeRole is not null && seen.Refusal == InsufficientPrivilege)
            {
                // A role of its own is granted only the tables its reads need (WP-9.4, R-25); it writes none, so a table it cannot read is done.
                continue;
            }

            seen.Rows.Should().Be(2, $"the {scope} scope reads both tenants' rows of {table}");
            read++;
            if (Schema.CrossTenantScopeRole is not null)
            {
                // The role writes nothing, whatever its scope or tenant setting; its seed row is read through the runtime role's own setting.
                ((await TryAsync(connection, Scope(scope), ($"UPDATE {Qualified(table)} SET tenant_id = tenant_id", []))).Rows ?? 0).Should().Be(0, $"the {scope} scope updates no row of {table}");
                ((await TryAsync(connection, Scope(scope), ($"DELETE FROM {Qualified(table)}", []))).Rows ?? 0).Should().Be(0, $"the {scope} scope deletes no row of {table}");
                ((await TryAsync(connection, Tenant(seed.TenantA), ($"DELETE FROM {Qualified(table)}", []))).Rows ?? 0).Should().Be(0, $"the role deletes no row of {table} under a tenant's setting");
                continue;
            }

            var row = await ReadRowAsync(connection, table, seed.TenantA);
            if (Schema.CrossTenantScopeWrites)
            {
                // The scope writes by design (the dispatcher's claim, the sweepers, erasure): it is entered by the run host's own background work, and
                // never by a caller's request; what it reads is still only rows.
                continue;
            }

            ((await TryAsync(connection, Scope(scope), ($"UPDATE {Qualified(table)} SET tenant_id = tenant_id", []))).Rows ?? 0)
                .Should().Be(0, $"the {scope} scope updates no row of {table}");
            ((await TryAsync(connection, Scope(scope), ($"DELETE FROM {Qualified(table)}", []))).Rows ?? 0)
                .Should().Be(0, $"the {scope} scope deletes no row of {table}");
            (await TryAsync(connection, Scope(scope), InsertCopy(table, row!, seed.TenantB))).Refusal.Should().Be(InsufficientPrivilege,
                $"the {scope} scope inserts no row into {table}");
        }

        read.Should().BePositive($"the {scope} scope reads at least one table of {Schema.Name}");
    }

    /// <summary>Where the database honours the scope across tenants for a role of its own (<see cref="TenancySchema.CrossTenantScopeRole"/>), the
    /// runtime role that sets the scope itself reads nothing with the scope alone and only its own tenant's rows with its tenant's setting, on every
    /// table; and it cannot take the role with <c>SET ROLE</c> (WP-9.4, R-25).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_runtime_role_that_sets_the_scope_itself_reads_no_other_tenants_rows()
    {
        var seed = await SeededAsync();
        var scope = Schema.CrossTenantScope ?? throw new InvalidOperationException($"$XunitDynamicSkip$the schema {Schema.Name} has no scope across tenants");
        var role = Schema.CrossTenantScopeRole ?? throw new InvalidOperationException($"$XunitDynamicSkip$the schema {Schema.Name} honours its scope for the runtime role");
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        foreach (var table in await TenantTablesAsync(connection))
        {
            (await TryAsync(connection, Scope(scope), ($"SELECT count(*) FROM {Qualified(table)}", []), scalar: true)).Rows
                .Should().Be(0, $"the database ignores the runtime role's {scope} scope on {table}");
            (await TryAsync(connection, async (c, t) =>
            {
                await SetTenantAsync(c, t, seed.TenantA, Ct);
                await SetScopeAsync(c, t, scope, Ct);
            }, ($"SELECT count(*) FROM {Qualified(table)} WHERE tenant_id <> $1", [seed.TenantA]), scalar: true)).Rows
                .Should().Be(0, $"with A's setting and the {scope} scope, the runtime role reads none of B's rows of {table}");
        }

        foreach (var scopeSetting in new[] { "management", "system" })
        {
            var table = (await TenantTablesAsync(connection))[0];
            (await TryAsync(connection, Scope(scopeSetting), ($"SELECT count(*) FROM {Qualified(table)}", []), scalar: true)).Rows
                .Should().Be(0, $"the scope {scopeSetting} is ignored for the runtime role too");
        }

        (await TryAsync(connection, null, ($"SET LOCAL ROLE {role}", []))).Refusal.Should().NotBeNull($"the runtime role cannot take {role}");
    }

    /// <summary>Every tenant-owned table has a <c>tenant_id</c> that is not null and leads its primary key, row-level security enabled and forced,
    /// and four policies; a global table has no <c>tenant_id</c>.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Every_tenant_table_has_the_tenant_first_in_its_key_forced_row_level_security_and_four_policies()
    {
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        var tables = await SchemaInspector.InspectAsync(connection, Schema.Name, default);
        tables.Should().NotBeEmpty($"the schema {Schema.Name} has tables");
        SchemaInspector.FindProblems(tables, Schema).Should().BeEmpty();
    }

    /// <summary>The runtime role cannot bypass row-level security, create a table, turn row-level security off, drop a policy, or change a table.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_runtime_role_cannot_bypass_row_level_security_or_change_the_schema()
    {
        await using var connection = await OpenRuntimeConnectionAsync(Ct);
        (await SchemaInspector.CanBypassRowSecurityAsync(connection, default)).Should().BeFalse("the runtime role has neither BYPASSRLS nor SUPERUSER");
        var table = (await TenantTablesAsync(connection))[0];
        (await TryAsync(connection, null, ($"CREATE TABLE {Qualified("tck_intruder")} (id int)", []))).Refusal.Should().NotBeNull("the runtime role cannot create a table");
        (await TryAsync(connection, null, ($"ALTER TABLE {Qualified(table)} DISABLE ROW LEVEL SECURITY", []))).Refusal.Should().NotBeNull("the runtime role cannot turn row-level security off");
        (await TryAsync(connection, null, ($"ALTER TABLE {Qualified(table)} NO FORCE ROW LEVEL SECURITY", []))).Refusal.Should().NotBeNull("the runtime role cannot stop forcing row-level security");
        (await TryAsync(connection, null, ($"DROP POLICY tenant_select ON {Qualified(table)}", []))).Refusal.Should().NotBeNull("the runtime role cannot drop a policy");
        (await TryAsync(connection, null, ($"ALTER TABLE {Qualified(table)} ADD COLUMN tck_intruder int", []))).Refusal.Should().NotBeNull("the runtime role cannot change a table");
    }

    private Func<DbConnection, DbTransaction, Task> Tenant(string tenant) => (c, t) => SetTenantAsync(c, t, tenant, Ct);

    private Func<DbConnection, DbTransaction, Task> Scope(string scope) => (c, t) => SetScopeAsync(c, t, scope, Ct);

    private async Task<SeededTenants> SeededAsync() => _seed ??= await SeedAsync(Ct);

    private async Task<List<string>> TenantTablesAsync(DbConnection connection) =>
        [.. (await SchemaInspector.InspectAsync(connection, Schema.Name, default)).Select(t => t.Name).Where(t => !Schema.GlobalTables.Contains(t))];

    private string Qualified(string table) => $"\"{Schema.Name}\".\"{table}\"";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SetAsync(DbConnection connection, DbTransaction transaction, string setting, string value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT set_config($1, $2, true)";
        SchemaInspector.AddParameter(command, setting);
        SchemaInspector.AddParameter(command, value);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<string>> TenantsSeenAsync(DbConnection connection, string table, string tenant)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, transaction, tenant, Ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT DISTINCT tenant_id FROM {Qualified(table)}";
        var tenants = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tenants.Add(reader.GetString(0));
            }
        }

        await transaction.RollbackAsync();
        return tenants;
    }

    // One row of the tenant, as (column, type, value as text), read under the tenant's own setting.
    private async Task<List<(string Column, string Type, object Value)>?> ReadRowAsync(DbConnection connection, string table, string tenant)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, transaction, tenant, Ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT a.attname, format_type(a.atttypid, a.atttypmod) FROM pg_attribute a
            WHERE a.attrelid = ($1 || '.' || $2)::regclass AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = '' AND a.attidentity <> 'a' ORDER BY a.attnum
            """;
        SchemaInspector.AddParameter(command, $"\"{Schema.Name}\"");
        SchemaInspector.AddParameter(command, $"\"{table}\"");
        var columns = new List<(string Name, string Type)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = $"SELECT {string.Join(", ", columns.Select(c => $"\"{c.Name}\"::text"))} FROM {Qualified(table)} LIMIT 1";
        List<(string, string, object)>? row = null;
        await using (var reader = await select.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                row = [.. columns.Select((c, i) => (c.Name, c.Type, reader.IsDBNull(i) ? (object)DBNull.Value : reader.GetString(i)))];
            }
        }

        await transaction.RollbackAsync();
        return row;
    }

    private (string Sql, object?[] Parameters) InsertCopy(string table, List<(string Column, string Type, object Value)> row, string tenant) =>
        ($"INSERT INTO {Qualified(table)} ({string.Join(", ", row.Select(c => $"\"{c.Column}\""))}) VALUES ({string.Join(", ", row.Select((c, i) => $"${i + 1}::{c.Type}"))})",
            [.. row.Select(c => c.Column == "tenant_id" ? tenant : c.Value)]);

    // Runs one statement in a transaction of its own that is rolled back, under the setting given or none. Returns the rows it changed or the scalar it
    // read; or, when the database refused it, the SQLSTATE of the refusal.
    private static async Task<(long? Rows, string? Refusal)> TryAsync(DbConnection connection, Func<DbConnection, DbTransaction, Task>? setting, (string Sql, object?[] Parameters) statement,
        bool scalar = false)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            if (setting is not null)
            {
                await setting(connection, transaction);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement.Sql;
            foreach (var value in statement.Parameters)
            {
                SchemaInspector.AddParameter(command, value);
            }

            return (scalar ? Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) : await command.ExecuteNonQueryAsync(), null);
        }
        catch (DbException exception)
        {
            return (null, exception.SqlState ?? "refused");
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }
}
