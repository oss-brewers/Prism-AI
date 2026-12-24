using Npgsql;
using Prism.Agents.Conformance.Isolation;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.1: the migration set creates a database from nothing with one command, applies each script once under contention, records its
/// checksum, and stops on a changed script.</summary>
[Trait("Category", "Integration")]
public sealed class MigrationTests(PostgresFixture db)
{
    [Fact]
    public async Task An_empty_database_reaches_the_current_version_with_one_command()
    {
        var owner = await db.NewDatabaseAsync();
        (await MigrationRunner.PendingAsync(owner, allowInsecureTransport: true, default)).Select(s => s.Name).Should().Equal(MigrationRunner.Scripts().Select(s => s.Name));

        var result = await MigrationRunner.MigrateAsync(owner, new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero), upTo: null, allowInsecureTransport: true, default);

        result.Applied.Should().Equal(MigrationRunner.Scripts().Select(s => s.Name));
        (result.Version, result.PartitionsCreated).Should().Be((MigrationRunner.SchemaVersion, MigrationRunner.PartitionMonths));
        (await PostgresFixture.ScalarAsync(owner, "SELECT version FROM prism_agents.schema_info WHERE component = 'prism_agents'")).Should().Be(MigrationRunner.SchemaVersion);
        (await PostgresFixture.ScalarAsync(owner, "SELECT checksum FROM prism_agents.schema_history WHERE script = 1")).Should().Be(MigrationRunner.Scripts()[0].Checksum);
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM pg_tables WHERE schemaname = 'prism_agents' AND tableowner <> 'prism_agents_owner'"))
            .Should().Be(0L, "the owner role owns every table, so that the runtime role owns none");
        (await PostgresFixture.ScalarAsync(owner, "SELECT nspowner::regrole::text FROM pg_namespace WHERE nspname = 'prism_agents'")).Should().Be("prism_agents_owner");
        (await MigrationRunner.PendingAsync(owner, allowInsecureTransport: true, default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Running_again_changes_nothing()
    {
        var (owner, _) = await db.NewMigratedDatabaseAsync();
        var before = await PostgresFixture.ScalarAsync(owner, "SELECT string_agg(relname, ',' ORDER BY relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'prism_agents'");

        var again = await MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);

        again.Applied.Should().BeEmpty();
        again.PartitionsCreated.Should().Be(0);
        (await PostgresFixture.ScalarAsync(owner, "SELECT string_agg(relname, ',' ORDER BY relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'prism_agents'"))
            .Should().Be(before);
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.schema_history")).Should().Be((long)MigrationRunner.Scripts().Count);
    }

    [Fact]
    public async Task Two_runners_at_once_apply_each_script_once()
    {
        var owner = await db.NewDatabaseAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default))));

        results.SelectMany(r => r.Applied).Should().Equal(MigrationRunner.Scripts().Select(s => s.Name), "one runner applies each script and the others find it applied");
        results.Sum(r => r.PartitionsCreated).Should().Be(MigrationRunner.PartitionMonths);
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.schema_history")).Should().Be((long)MigrationRunner.Scripts().Count);
    }

    [Fact]
    public async Task A_changed_script_is_detected_and_stops_the_run()
    {
        var (owner, _) = await db.NewMigratedDatabaseAsync();
        await PostgresFixture.ExecuteAsync(owner, "UPDATE prism_agents.schema_history SET checksum = repeat('0', 64) WHERE script = 1");

        var run = () => MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);

        (await run.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("V0001__baseline.sql").And.Contain("immutable");
    }

    [Fact]
    public async Task A_login_that_is_not_the_owner_may_not_migrate()
    {
        var owner = await db.NewDatabaseAsync();
        await MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);
        var run = () => MigrationRunner.MigrateAsync(PostgresFixture.AppOf(owner), DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);

        (await run.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("neither a superuser nor a member of prism_agents_owner");
    }

    /// <summary>The levels a database can be at before the latest: after each script but the last (WP-9.3).</summary>
    public static TheoryData<int> EarlierLevels => [.. MigrationRunner.Scripts().Select(s => s.Number).SkipLast(1)];

    [Theory]
    [MemberData(nameof(EarlierLevels))]
    public async Task A_database_at_an_earlier_migration_level_upgrades_to_the_latest_with_its_data(int level)
    {
        var upgraded = await db.NewDatabaseAsync();
        await MigrationRunner.MigrateAsync(upgraded, DateTimeOffset.UtcNow, level, allowInsecureTransport: true, default);
        await PostgresFixture.ExecuteAsync(upgraded, "INSERT INTO prism_agents.tenants (tenant_id, status, created_at) VALUES ('kept', 'active', now())");
        var fresh = await db.NewDatabaseAsync();
        await MigrationRunner.MigrateAsync(fresh, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);

        var result = await MigrationRunner.MigrateAsync(upgraded, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);

        result.Applied.Should().Equal(MigrationRunner.Scripts().Where(s => s.Number > level).Select(s => s.Name));
        (await CatalogAsync(upgraded)).Should().Equal(await CatalogAsync(fresh), "an upgraded database is the database a fresh migration makes");
        (await PostgresFixture.ScalarAsync(upgraded, "SELECT status FROM prism_agents.tenants WHERE tenant_id = 'kept'")).Should().Be("active", "the data survives the upgrade");
        (await PostgresFixture.ScalarAsync(upgraded, "SELECT max(script) FROM prism_agents.schema_history")).Should().Be(MigrationRunner.Scripts()[^1].Number);
    }

    [Fact]
    public async Task Each_migration_only_adds_to_what_the_level_before_it_reads()
    {
        // Expand and contract (design 11, section 12; WP-9.3): every table and column of a level is still there, of the same type, at the next, so
        // that the release before can run against the database while the next one rolls out. Checked on the schema the scripts make, not their text.
        var database = await db.NewDatabaseAsync();
        var removed = new List<string>();
        var before = new HashSet<string>(StringComparer.Ordinal);
        foreach (var script in MigrationRunner.Scripts())
        {
            await MigrationRunner.MigrateAsync(database, DateTimeOffset.UtcNow, script.Number, allowInsecureTransport: true, default);
            var now = (await ColumnsAsync(database)).ToHashSet(StringComparer.Ordinal);
            removed.AddRange(before.Except(now, StringComparer.Ordinal).Select(c => $"{script.Name} removes or changes {c}"));
            before = now;
        }

        removed.Should().BeEmpty();
    }

    [Fact]
    public async Task The_expand_and_contract_check_rejects_a_destructive_script()
    {
        var (owner, _) = await db.NewMigratedDatabaseAsync();
        var destructive = new MigrationScript(MigrationRunner.Scripts()[^1].Number + 1, "V9999__contract.sql",
            "ALTER TABLE prism_agents.runs RENAME COLUMN output TO answer;\nALTER TABLE prism_agents.sessions DROP COLUMN expires_at;", "x");
        var before = (await ColumnsAsync(owner)).ToHashSet(StringComparer.Ordinal);

        await PostgresFixture.ExecuteAsync(owner, "SET ROLE prism_agents_owner; " + destructive.Sql);

        MigrationRunner.FindDestructive(destructive).Should().HaveCount(2, "the pipeline's check of the scripts' text names both statements");
        before.Except(await ColumnsAsync(owner), StringComparer.Ordinal).Should().BeEquivalentTo(["runs.output bytea", "sessions.expires_at timestamp with time zone"],
            "the check of the schema the scripts make finds what the release before still reads");
    }

    // Every column of the schema's tables (partitions aside), with its type.
    private static async Task<List<string>> ColumnsAsync(string owner) => await ListAsync(owner, """
        SELECT c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
          FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'prism_agents' AND c.relkind IN ('r', 'p') AND NOT c.relispartition AND a.attnum > 0 AND NOT a.attisdropped
         ORDER BY 1
        """);

    // What makes up the schema: columns, constraints, indexes, policies, grants, functions and their bodies, partitions aside.
    private static async Task<List<string>> CatalogAsync(string owner) => [.. (await ColumnsAsync(owner)).Concat(await ListAsync(owner, """
        SELECT 'constraint ' || c.relname || '.' || k.conname || ' ' || pg_get_constraintdef(k.oid)
          FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'prism_agents' AND NOT c.relispartition
        UNION ALL
        SELECT 'index ' || i.indexdef FROM pg_indexes i JOIN pg_class c ON c.relname = i.tablename AND c.relnamespace = 'prism_agents'::regnamespace
         WHERE i.schemaname = 'prism_agents' AND NOT c.relispartition
        UNION ALL
        SELECT 'policy ' || p.tablename || '.' || p.policyname || ' ' || p.cmd || ' ' || array_to_string(p.roles, ',') || ' ' || coalesce(p.qual, '') || ' ' || coalesce(p.with_check, '')
          FROM pg_policies p JOIN pg_class c ON c.relname = p.tablename AND c.relnamespace = 'prism_agents'::regnamespace
         WHERE p.schemaname = 'prism_agents' AND NOT c.relispartition
        UNION ALL
        SELECT 'grant ' || g.grantee || ' ' || g.privilege_type || ' ' || g.table_name FROM information_schema.role_table_grants g
          JOIN pg_class c ON c.relname = g.table_name AND c.relnamespace = 'prism_agents'::regnamespace
         WHERE g.table_schema = 'prism_agents' AND NOT c.relispartition
        UNION ALL
        SELECT 'function ' || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ') ' || md5(p.prosrc) || ' ' || coalesce(array_to_string(p.proacl, ','), '')
          FROM pg_proc p WHERE p.pronamespace = 'prism_agents'::regnamespace
        UNION ALL
        SELECT 'rls ' || c.relname || ' ' || c.relrowsecurity || ' ' || c.relforcerowsecurity
          FROM pg_class c WHERE c.relnamespace = 'prism_agents'::regnamespace AND c.relkind IN ('r', 'p') AND NOT c.relispartition
        ORDER BY 1
        """)).Order(StringComparer.Ordinal)];

    private static async Task<List<string>> ListAsync(string connectionString, string sql)
    {
        var rows = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [Fact]
    public async Task The_server_is_a_supported_version()
    {
        db.ServerVersion.Should().BeInRange(PostgreSqlStoreOptions.LowestServerVersion, new PostgreSqlStoreOptions().MaxServerVersion,
            $"the image {PostgresFixture.Image} is a supported PostgreSQL; the matrix runs 15, 16, 17 and 18 one at a time");
        db.FirstMigration.Applied.Should().NotBeEmpty();
    }
}

/// <summary>WP-3.1: the start-up check refuses a schema with no version, an older or another major version, a server outside the supported range,
/// and starts on a matching schema or a newer minor version of it.</summary>
[Trait("Category", "Integration")]
public sealed class SchemaGuardTests(PostgresFixture db)
{
    [Fact]
    public async Task A_matching_schema_starts()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        await SchemaGuard.CheckAsync(stores.Connections.SharedDatabase, new PostgreSqlStoreOptions(), default);
    }

    [Fact]
    public async Task A_database_with_no_schema_refuses_and_names_the_command_to_run()
    {
        var owner = await db.NewDatabaseAsync();
        await PostgresFixture.ExecuteAsync(owner, $"GRANT CONNECT ON DATABASE {new NpgsqlConnectionStringBuilder(owner).Database} TO {PostgresFixture.AppLogin}");
        var error = await RefusalAsync(PostgresFixture.AppOf(owner));
        error.Message.Should().Contain("no schema prism_agents").And.Contain("prism-agents migrate");
    }

    [Theory]
    [InlineData("0.9", "older than this release needs")]
    [InlineData("1.0", null)]
    [InlineData("1.7", null)]
    [InlineData("2.0", "another major version")]
    public async Task The_schema_version_is_checked(string version, string? refusal)
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await PostgresFixture.ExecuteAsync(owner, "UPDATE prism_agents.schema_info SET version = $1 WHERE component = 'prism_agents'", version);
        if (refusal is null)
        {
            await using var stores = PostgresFixture.StoresOver(app);
            await SchemaGuard.CheckAsync(stores.Connections.SharedDatabase, new PostgreSqlStoreOptions(), default);
            return;
        }

        var error = await RefusalAsync(app);
        error.Message.Should().Contain(refusal).And.Contain("prism-agents migrate");
    }

    [Fact]
    public async Task A_server_outside_the_supported_versions_refuses()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var check = () => SchemaGuard.CheckAsync(stores.Connections.SharedDatabase,
            new PostgreSqlStoreOptions { MinServerVersion = db.ServerVersion + 1, MaxServerVersion = db.ServerVersion + 2 }, default);
        (await check.Should().ThrowAsync<AgentConfigurationException>()).Which.Message.Should().Contain($"PostgreSQL {db.ServerVersion}");
    }

    [Fact]
    public async Task An_unreachable_database_is_a_transient_failure()
    {
        await using var stores = PostgresFixture.StoresOver(new NpgsqlConnectionStringBuilder(db.AppConnectionString) { Port = 1, Timeout = 2 }.ConnectionString);
        var check = () => SchemaGuard.CheckAsync(stores.Connections.SharedDatabase, new PostgreSqlStoreOptions(), default);
        await check.Should().ThrowAsync<TransientPortException>();
    }

    private static async Task<AgentConfigurationException> RefusalAsync(string app)
    {
        await using var stores = PostgresFixture.StoresOver(app);
        var check = () => SchemaGuard.CheckAsync(stores.Connections.SharedDatabase, new PostgreSqlStoreOptions(), default);
        return (await check.Should().ThrowAsync<AgentConfigurationException>()).Which;
    }
}

/// <summary>WP-3.1: the runtime role cannot weaken isolation (STO-6): it cannot create, alter or drop, disable row-level security, or change an audit
/// record; and start-up refuses a superuser, a role with <c>BYPASSRLS</c>, and a member of the owner role.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class DatabaseRoleTests(PostgresFixture db)
{
    public static TheoryData<string> SchemaChanges => new()
    {
        "CREATE TABLE prism_agents.intruder (id int)",
        "ALTER TABLE prism_agents.runs ADD COLUMN intruder int",
        "ALTER TABLE prism_agents.runs DISABLE ROW LEVEL SECURITY",
        "ALTER TABLE prism_agents.runs NO FORCE ROW LEVEL SECURITY",
        "DROP POLICY tenant_select ON prism_agents.runs",
        "CREATE POLICY intruder ON prism_agents.runs FOR SELECT USING (true)",
        "DROP TABLE prism_agents.runs",
        "TRUNCATE prism_agents.runs",
        "DROP TRIGGER audit_records_append_only ON prism_agents.audit_records",
        "UPDATE prism_agents.schema_info SET version = '9.9'",
        "SELECT prism_agents.enable_tenant_policies('runs')",
        "SET ROLE prism_agents_owner",
    };

    [Theory]
    [MemberData(nameof(SchemaChanges))]
    public async Task The_runtime_role_cannot_change_the_schema(string sql)
    {
        var run = () => PostgresFixture.ExecuteAsync(db.AppConnectionString, sql);
        (await run.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().BeOneOf("42501", "42883", "22023");
    }

    [Fact]
    public async Task An_audit_record_cannot_be_changed_or_deleted_by_the_runtime_role_even_under_its_tenant()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = new Tenancy.TenantId("audit-" + Guid.NewGuid().ToString("N")[..8]);
        await stores.Audit.AppendAsync(tenant, new Storage.AuditRecordDraft { ActorKind = "user", ActorId = "u", Action = "a", TargetKind = "t", TargetId = "x", Outcome = "success", At = DateTimeOffset.UtcNow }, default);
        foreach (var sql in new[] { "UPDATE prism_agents.audit_records SET outcome = 'forged' WHERE tenant_id = $1", "DELETE FROM prism_agents.audit_records WHERE tenant_id = $1" })
        {
            await using var connection = new NpgsqlConnection(db.AppConnectionString);
            await connection.OpenAsync();
            await using var batch = new NpgsqlBatch(connection) { BatchCommands = { new NpgsqlBatchCommand("CALL prism_agents.enter_session($1, '')") { Parameters = { new() { Value = tenant.Value } } }, new NpgsqlBatchCommand(sql) { Parameters = { new() { Value = tenant.Value } } } } };
            var run = () => batch.ExecuteNonQueryAsync();
            (await run.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
        }

        (await stores.Audit.VerifyAsync(tenant, Storage.AuditRange.All, default)).Should().Be(new Storage.AuditVerification(true, 1));
    }

    [Fact]
    public async Task The_owner_changing_a_record_is_found_by_verification()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = new Tenancy.TenantId("tamper-" + Guid.NewGuid().ToString("N")[..8]);
        for (var i = 0; i < 3; i++)
        {
            await stores.Audit.AppendAsync(tenant, new Storage.AuditRecordDraft { ActorKind = "user", ActorId = "u", Action = "a", TargetKind = "t", TargetId = $"x{i}", Outcome = "success", At = DateTimeOffset.UtcNow }, default);
        }

        await PostgresFixture.ExecuteAsync(db.OwnerConnectionString, "UPDATE prism_agents.audit_records SET outcome = 'forged' WHERE tenant_id = $1 AND sequence = 2", tenant.Value);

        (await stores.Audit.VerifyAsync(tenant, Storage.AuditRange.All, default)).Should().BeEquivalentTo(new { Intact = false, FirstBrokenSequence = 2L });
    }

    [Theory]
    [InlineData("SUPERUSER", "a superuser")]
    [InlineData("BYPASSRLS", "BYPASSRLS")]
    [InlineData("OWNER", "a member of prism_agents_owner")]
    public async Task Start_up_refuses_a_role_that_could_weaken_isolation(string kind, string named)
    {
        var login = "guard_" + kind.ToLowerInvariant();
        var attribute = kind == "OWNER" ? "NOBYPASSRLS" : kind;
        await PostgresFixture.ExecuteAsync(db.OwnerConnectionString, $"""
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{login}') THEN
                CREATE ROLE {login} LOGIN PASSWORD 'guard-password' {attribute}; END IF; END $$;
            GRANT prism_agents_app TO {login};
            """);
        if (kind == "OWNER")
        {
            await PostgresFixture.ExecuteAsync(db.OwnerConnectionString, $"GRANT prism_agents_owner TO {login}");
        }

        await using var stores = PostgresFixture.StoresOver(new NpgsqlConnectionStringBuilder(db.AppConnectionString) { Username = login, Password = "guard-password" }.ConnectionString);
        var check = () => SchemaGuard.CheckAsync(stores.Connections.SharedDatabase, new PostgreSqlStoreOptions(), default);
        (await check.Should().ThrowAsync<AgentConfigurationException>()).Which.Message.Should().Contain(named).And.Contain("prism_agents_app");
    }
}

/// <summary>WP-3.1: the SQL half of WP-1.3's tenant column: every table but the global ones has a <c>tenant_id</c> that is not null and leads its
/// primary key, and the schema holds the tables of design 02, section 4.</summary>
[Trait("Category", "Integration")]
public sealed class SchemaTenantColumnTests(PostgresFixture db)
{
    private static readonly string[] Global = ["agent_versions", "schema_info", "schema_history"];

    [Fact]
    public async Task Every_table_but_the_global_ones_has_the_tenant_first_in_its_key()
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync();
        var tables = await SchemaInspector.InspectAsync(connection, "prism_agents", default);
        tables.Select(t => t.Name).Should().BeEquivalentTo(
        [
            "tenants", "tenant_settings", "tenant_quotas", "quota_usage", "agent_versions", "sessions", "session_messages", "runs", "run_steps", "run_tool_calls",
            "run_context_items", "audit_records", "audit_heads", "files", "file_chunks", "operations", "schema_info", "schema_history",
        ], "design 02, section 4 lists them, with schema_history for the checksums of the migration set");
        tables.Where(t => !Global.Contains(t.Name)).Should().OnlyContain(t => t.HasTenantColumn && t.TenantColumnNotNull && t.TenantFirstInKey);
        tables.Where(t => Global.Contains(t.Name)).Should().OnlyContain(t => !t.HasTenantColumn);
    }
}

/// <summary>WP-3.1: the catalogue query that lists tables without forced row-level security returns none, and a statement with no tenant set
/// returns nothing and inserts nothing.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class RowLevelSecurityTests(PostgresFixture db)
{
    [Fact]
    public async Task No_table_with_a_tenant_column_lacks_forced_row_level_security_or_its_four_policies()
    {
        var missing = await PostgresFixture.ScalarAsync(db.OwnerConnectionString, """
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prism_agents' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id')
              AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                   OR (SELECT count(DISTINCT p.cmd) FROM pg_policies p WHERE p.schemaname = n.nspname AND p.tablename = c.relname AND p.cmd <> 'ALL') <> 4)
            """);
        missing.Should().Be(0L);
    }

    [Fact]
    public async Task With_no_tenant_set_a_query_returns_nothing_and_an_insert_fails()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = new Tenancy.TenantId("rls-" + Guid.NewGuid().ToString("N")[..8]);
        await stores.Tenants.CreateAsync(tenant, new Storage.NewTenant { CreatedAt = DateTimeOffset.UtcNow }, default);
        (await PostgresFixture.ScalarAsync(db.AppConnectionString, "SELECT count(*) FROM prism_agents.tenants")).Should().Be(0L, "a statement outside any tenant's transaction sees no row");
        var insert = () => PostgresFixture.ExecuteAsync(db.AppConnectionString, "INSERT INTO prism_agents.tenants (tenant_id, status, created_at) VALUES ('nobody', 'active', now())");
        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
        (await PostgresFixture.ScalarAsync(db.OwnerConnectionString, "SELECT count(*) FROM prism_agents.tenants WHERE tenant_id = $1", tenant.Value)).Should().Be(1L);
    }

    [Fact]
    public async Task The_setting_is_local_to_its_transaction_and_does_not_outlive_it_on_a_pooled_connection()
    {
        await using var stores = PostgresFixture.StoresOver(new NpgsqlConnectionStringBuilder(db.AppConnectionString) { MaxPoolSize = 1 }.ConnectionString);
        var tenant = new Tenancy.TenantId("pool-" + Guid.NewGuid().ToString("N")[..8]);
        await stores.Tenants.CreateAsync(tenant, new Storage.NewTenant { CreatedAt = DateTimeOffset.UtcNow }, default);
        (await stores.Tenants.GetAsync(tenant, default)).Should().NotBeNull();
        await using var connection = await ((System.Data.Common.DbDataSource)stores.Connections.SharedDatabase).OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT coalesce(current_setting('prism.tenant_id', true), ''), (SELECT count(*) FROM prism_agents.tenants)";
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        (reader.GetString(0), reader.GetInt64(1)).Should().Be((string.Empty, 0L), "the pooled connection the store used keeps no tenant after its transaction");
    }
}
