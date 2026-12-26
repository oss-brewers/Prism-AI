using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T0.6: the tenant is local to a transaction, and a pooled connection never carries one.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class TenancyInterceptorTests(PostgreSqlFixture postgres)
{
    private static async Task<string> SettingAsync(StudioTransaction tx, string name)
    {
        await using var command = tx.Command("SELECT coalesce(current_setting(@name, true), '')");
        command.Parameters.AddWithValue("name", name);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task A_transaction_carries_the_ambient_workspace()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await using var tx = await db.Source.BeginAsync(TestContext.Current.CancellationToken);
            (await SettingAsync(tx, TenancySettings.Tenant)).Should().Be("acme");
            (await SettingAsync(tx, TenancySettings.SystemScope)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Outside_every_scope_a_transaction_has_no_tenant()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        await using var tx = await db.Source.BeginAsync(TestContext.Current.CancellationToken);
        (await SettingAsync(tx, TenancySettings.Tenant)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_setting_is_local_to_the_transaction_and_never_returns_to_the_pool()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var builder = new NpgsqlDataSourceBuilder(db.AppConnectionString) { ConnectionStringBuilder = { MaxPoolSize = 1 } };
        await using var single = builder.Build();
        var source = new StudioDataSource(single);
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await using var tx = await source.BeginAsync(TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }

        // The pool has one connection, so this is the same physical connection: it holds no tenant.
        await using var connection = await single.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT coalesce(current_setting('prism.tenant_id', true), '')", connection);
        ((string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().BeEmpty();
    }

    [Fact]
    public async Task A_scope_of_one_workspace_cannot_open_inside_another()
    {
        using var acme = WorkspaceScope.Begin(new WorkspaceId("acme"));
        FluentActions.Invoking(() => WorkspaceScope.Begin(new WorkspaceId("globex"))).Should().Throw<InvalidOperationException>();
        await Task.CompletedTask;
    }
}

/// <summary>T0.6, STU-SEC-1: with forced row-level security on a fixture table, a second workspace reads and writes nothing of the first; a
/// system scope does, and is recorded.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RowLevelSecurityTests(PostgreSqlFixture postgres)
{
    private static async Task<StoreDatabase> WithFixtureTableAsync(PostgreSqlFixture postgres)
    {
        var db = await StoreDatabase.CreateAsync(postgres);
        await db.ExecuteAsOwnerAsync("""
            CREATE TABLE prism_studio.fixture_notes (id integer PRIMARY KEY, workspace_id text NOT NULL, body text NOT NULL);
            SELECT prism_studio.enable_tenant_isolation('prism_studio.fixture_notes');
            GRANT SELECT, INSERT, UPDATE, DELETE ON prism_studio.fixture_notes TO prism_studio_app;
            """);
        return db;
    }

    private static async Task<int> ExecuteAsync(StudioDataSource source, string sql)
    {
        await using var tx = await source.BeginAsync(TestContext.Current.CancellationToken);
        int result;
        await using (var command = tx.Command(sql))
        {
            result = sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture)
                : await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await tx.CommitAsync(TestContext.Current.CancellationToken);
        return result;
    }

    [Fact]
    public async Task A_second_workspace_reads_and_writes_nothing_of_the_first()
    {
        await using var db = await WithFixtureTableAsync(postgres);
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            (await ExecuteAsync(db.Source, "INSERT INTO prism_studio.fixture_notes VALUES (1, 'acme', 'mine')")).Should().Be(1);
        }

        using (WorkspaceScope.Begin(new WorkspaceId("globex")))
        {
            (await ExecuteAsync(db.Source, "SELECT count(*) FROM prism_studio.fixture_notes")).Should().Be(0);
            (await ExecuteAsync(db.Source, "UPDATE prism_studio.fixture_notes SET body = 'stolen'")).Should().Be(0);
            (await ExecuteAsync(db.Source, "DELETE FROM prism_studio.fixture_notes")).Should().Be(0);
            await FluentActions.Awaiting(() => ExecuteAsync(db.Source, "INSERT INTO prism_studio.fixture_notes VALUES (2, 'acme', 'forged')"))
                .Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "42501");
        }

        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            (await ExecuteAsync(db.Source, "SELECT count(*) FROM prism_studio.fixture_notes WHERE body = 'mine'")).Should().Be(1);
        }
    }

    [Fact]
    public async Task Without_a_scope_nothing_a_workspace_owns_is_visible()
    {
        await using var db = await WithFixtureTableAsync(postgres);
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await ExecuteAsync(db.Source, "INSERT INTO prism_studio.fixture_notes VALUES (1, 'acme', 'mine')");
        }

        (await ExecuteAsync(db.Source, "SELECT count(*) FROM prism_studio.fixture_notes")).Should().Be(0);
    }

    [Fact]
    public async Task A_system_scope_sees_every_workspace_and_is_recorded()
    {
        await using var db = await WithFixtureTableAsync(postgres);
        foreach (var workspace in new[] { "acme", "globex" })
        {
            using (WorkspaceScope.Begin(new WorkspaceId(workspace)))
            {
                await ExecuteAsync(db.Source, $"INSERT INTO prism_studio.fixture_notes VALUES ({(workspace == "acme" ? 1 : 2)}, '{workspace}', 'x')");
            }
        }

        var auditor = new RecordingAuditor();
        using (new SystemScope(auditor, TimeProvider.System).Begin("retention"))
        {
            (await ExecuteAsync(db.Source, "SELECT count(*) FROM prism_studio.fixture_notes")).Should().Be(2);
        }

        auditor.Records.Should().ContainSingle().Which.Reason.Should().Be("retention");
    }

    [Fact]
    public async Task The_application_role_is_neither_superuser_nor_able_to_bypass_row_level_security()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        await using var connection = await db.App.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user", connection);
        ((bool)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().BeFalse();
    }

    [Fact]
    public async Task Every_table_that_has_no_workspace_column_is_on_the_list_of_L02_section_9()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT c.relname, c.relrowsecurity AND c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped)
              FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p')
            """, connection);
        var withoutWorkspace = new List<string>();
        var unprotected = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                if (!reader.GetBoolean(2))
                {
                    withoutWorkspace.Add(reader.GetString(0));
                }
                else if (!reader.GetBoolean(1))
                {
                    unprotected.Add(reader.GetString(0));
                }
            }
        }

        // workspaces: its key is the slug, and its row-level security runs on that key (0003_workspaces.sql).
        string[] allowed = ["workspaces", "users", "user_logins", "user_passkeys", "user_tokens", "user_sessions", "scim_tokens", "scim_users", "groups", "group_members", "settings",
            "host_data_protection_keys", "schema_info", "leases", "rate_counters", "signing_keys"];
        withoutWorkspace.Should().OnlyContain(t => allowed.Contains(t));
        unprotected.Should().BeEmpty("every table with a workspace column has forced row-level security");
    }
}
