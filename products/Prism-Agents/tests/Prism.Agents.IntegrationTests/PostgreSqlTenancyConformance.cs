using System.Data.Common;
using Npgsql;
using Prism.Agents.Conformance.Isolation;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Testing;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.5: <c>TCK-TENANCY</c>, the database half, on the schema <c>prism_agents</c> (exit criterion 2 of phase 3): with the runtime role, no
/// statement returns or changes another tenant's row, with or without a correct <c>WHERE</c> clause.</summary>
[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public sealed class PostgreSqlTenancyConformance(PostgresFixture db) : PrismAgentsTenancySuite(db);

/// <summary>WP-3.5: the suite fails a schema with a table added without its guards, and a role that can bypass row-level security (the self-tests of
/// "Done when").</summary>
[Trait("Category", "Security")]
[Trait("Category", "Integration")]
public sealed class TenancyConformanceSelfTests(PostgresFixture db)
{
    private const string BypassLogin = "tck_bypass_login";
    private const string BypassPassword = "bypass-password-for-tests";

    public static TheoryData<string, string> UnguardedTables => new()
    {
        { "no row-level security", "CREATE TABLE prism_agents.tck_broken (tenant_id text NOT NULL, n int NOT NULL, PRIMARY KEY (tenant_id, n))" },
        { "row-level security not forced", "CREATE TABLE prism_agents.tck_broken (tenant_id text NOT NULL, n int NOT NULL, PRIMARY KEY (tenant_id, n)); SELECT prism_agents.enable_tenant_policies('tck_broken'); ALTER TABLE prism_agents.tck_broken NO FORCE ROW LEVEL SECURITY" },
        { "three policies", "CREATE TABLE prism_agents.tck_broken (tenant_id text NOT NULL, n int NOT NULL, PRIMARY KEY (tenant_id, n)); SELECT prism_agents.enable_tenant_policies('tck_broken'); DROP POLICY tenant_delete ON prism_agents.tck_broken" },
        { "the tenant not first in the key", "CREATE TABLE prism_agents.tck_broken (tenant_id text NOT NULL, n int NOT NULL, PRIMARY KEY (n, tenant_id)); SELECT prism_agents.enable_tenant_policies('tck_broken')" },
        { "no tenant column", "CREATE TABLE prism_agents.tck_broken (n int PRIMARY KEY)" },
        { "a tenant column that may be null", "CREATE TABLE prism_agents.tck_broken (tenant_id text, n int NOT NULL, UNIQUE (tenant_id, n)); SELECT prism_agents.enable_tenant_policies('tck_broken')" },
    };

    [Theory]
    [MemberData(nameof(UnguardedTables))]
    public async Task The_schema_case_fails_a_table_added_without_its_guards(string flaw, string sql)
    {
        var suite = new Suite(db);
        await PostgresFixture.ExecuteAsync(await suite.OwnerAsync(), sql);

        var failure = await Record.ExceptionAsync(suite.Every_tenant_table_has_the_tenant_first_in_its_key_forced_row_level_security_and_four_policies);

        failure.Should().NotBeNull($"a table with {flaw} fails the suite");
        failure!.Message.Should().Contain("tck_broken");
    }

    [Fact]
    public async Task A_table_with_policies_that_admit_every_tenant_fails_the_row_cases()
    {
        var suite = new Suite(db);
        // The four policies exist, and the select policy admits every row: the schema case passes, the attack of the rows does not.
        await PostgresFixture.ExecuteAsync(await suite.OwnerAsync(), """
            DROP POLICY tenant_select ON prism_agents.operations;
            CREATE POLICY tenant_select ON prism_agents.operations FOR SELECT USING (true);
            """);
        await suite.Every_tenant_table_has_the_tenant_first_in_its_key_forced_row_level_security_and_four_policies();
        (await Record.ExceptionAsync(suite.A_select_without_a_where_clause_returns_only_the_tenants_own_rows_on_every_table))
            .Should().NotBeNull("tenant A reads B's operations");
    }

    [Fact]
    public async Task The_scope_case_fails_a_select_policy_that_honours_the_runtime_roles_scope()
    {
        var suite = new Suite(db);
        // The rule before V0012 (WP-9.4, R-25): the scope admitted every role that set it.
        await PostgresFixture.ExecuteAsync(await suite.OwnerAsync(), """
            ALTER POLICY tenant_select ON prism_agents.runs USING (tenant_id = current_setting('prism.tenant_id', true) OR current_setting('prism.scope', true) IN ('management', 'system'));
            """);

        var failure = await Record.ExceptionAsync(suite.The_runtime_role_that_sets_the_scope_itself_reads_no_other_tenants_rows);

        failure.Should().NotBeNull("the runtime role reads every tenant's runs by setting the scope");
        failure!.Message.Should().Contain("runs");
    }

    [Fact]
    public async Task The_row_and_role_cases_fail_a_role_that_can_bypass_row_level_security()
    {
        await PostgresFixture.ExecuteAsync(db.OwnerConnectionString, $"""
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{BypassLogin}') THEN
                CREATE ROLE {BypassLogin} LOGIN PASSWORD '{BypassPassword}' BYPASSRLS; END IF; END $$;
            GRANT prism_agents_app TO {BypassLogin};
            """);
        var suite = new Suite(db, connectAs: (BypassLogin, BypassPassword));

        (await Record.ExceptionAsync(suite.A_select_without_a_where_clause_returns_only_the_tenants_own_rows_on_every_table))
            .Should().NotBeNull("a role that bypasses row-level security reads B's rows under A's setting");
        (await Record.ExceptionAsync(suite.With_no_setting_nothing_is_returned_and_nothing_is_written))
            .Should().NotBeNull("a role that bypasses row-level security reads rows with no setting");
        (await Record.ExceptionAsync(suite.The_runtime_role_cannot_bypass_row_level_security_or_change_the_schema))
            .Should().NotBeNull("the role can bypass row-level security");
    }

    private sealed class Suite(PostgresFixture db, (string User, string Password)? connectAs = null) : PrismAgentsTenancySuite(db, connectAs);
}

/// <summary>The database half of <c>TCK-TENANCY</c> on a database of its own: two tenants are seeded through the PostgreSQL stores, and the tables
/// that no store of this release writes yet (<c>run_context_items</c>, <c>operations</c>) as the runtime role, under each tenant's setting, as their
/// work packages' code will. The run store takes a root run's slot in <c>quota_usage</c> itself (WP-3.4); the seed adds that row only where the
/// store has not.</summary>
public abstract class PrismAgentsTenancySuite(PostgresFixture db, (string User, string Password)? connectAs = null) : TenancyConformance
{
    private Task<(string Owner, string App)>? _database;

    protected override TenancySchema Schema { get; } = new("prism_agents", ["agent_versions", "schema_info", "schema_history"]) { CrossTenantScopeRole = "prism_agents_management" };

    public async Task<string> OwnerAsync() => (await DatabaseAsync()).Owner;

    protected override async ValueTask<SeededTenants> SeedAsync(CancellationToken ct)
    {
        var (_, app) = await DatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        var tenants = new TwoTenantFixture("tck");
        var ticks = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero).UtcTicks;
        var seed = await TwoTenantSeed.SeedAsync(new StoreSet(stores.Runs, stores.Journal, stores.Sessions, stores.Tenants, stores.Audit, stores.Files), tenants,
            () => new DateTimeOffset(Interlocked.Add(ref ticks, TimeSpan.TicksPerSecond), TimeSpan.Zero), ct);
        foreach (var tenant in new[] { seed.First, seed.Second })
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(ct);
            await using var batch = new NpgsqlBatch(connection)
            {
                BatchCommands =
                {
                    Command("CALL prism_agents.enter_session($1, '')", tenant.Tenant.Value),
                    Command("""
                        INSERT INTO prism_agents.run_context_items (tenant_id, run_id, step_index, provider_key, cadence, content, content_sha256, created_at)
                        VALUES ($1, $2, 0, 'memory', 'run', '\x01007b7d'::bytea, sha256('{}'::bytea), now())
                        """, tenant.Tenant.Value, tenant.Run.Value),
                    Command("INSERT INTO prism_agents.quota_usage (tenant_id, kind, used, updated_at) VALUES ($1, 'concurrent_runs', 1, now()) ON CONFLICT (tenant_id, kind) DO NOTHING", tenant.Tenant.Value),
                    Command("""
                        INSERT INTO prism_agents.operations (tenant_id, id, kind, state, requested_by, requested_at)
                        VALUES ($1, $2, 'tenant_export', 'pending', 'seed', now())
                        """, tenant.Tenant.Value, Guid.NewGuid().ToString("D")),
                },
            };
            await batch.ExecuteNonQueryAsync(ct);
        }

        return new SeededTenants(seed.First.Tenant.Value, seed.Second.Tenant.Value);
    }

    protected override async ValueTask<DbConnection> OpenRuntimeConnectionAsync(CancellationToken ct)
    {
        var app = (await DatabaseAsync()).App;
        var connection = new NpgsqlConnection(connectAs is { } login ? new NpgsqlConnectionStringBuilder(app) { Username = login.User, Password = login.Password }.ConnectionString : app);
        await connection.OpenAsync(ct);
        return connection;
    }

    // Reads across tenants as a login of prism_agents_management (WP-9.4, R-25).
    protected override async ValueTask<DbConnection> OpenCrossTenantConnectionAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(PostgresFixture.ManagementOf((await DatabaseAsync()).App));
        await connection.OpenAsync(ct);
        return connection;
    }

    private Task<(string Owner, string App)> DatabaseAsync() => _database ??= db.NewMigratedDatabaseAsync();

    private static NpgsqlBatchCommand Command(string sql, params object[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }
}
