using System.Data.Common;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Npgsql;
using Prism.Agents.Conformance.Isolation;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using Prism.Workflows.Stores.PostgreSql;
using Prism.Workflows.Testing;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-4.12, <c>TCK-TENANCY</c> on <c>prism_workflow</c> (design 09, section 4; TEN-4, TEN-11, FLW-7): the database half of the isolation
/// suite of WP-3.5 on every table of Prism AI Workflow's schema, under its application role and its own pair of settings
/// (<c>prism_workflow.tenant_id</c>, <c>prism_workflow.scope</c>): a tenant's statement reaches its own rows only, with or without a correct
/// <c>WHERE</c> clause; one with no setting reaches nothing; every table carries the tenant, forced row-level security and four policies; and the
/// role can neither bypass row-level security nor change the schema. The schema differs from <c>prism_agents</c> where its design does, and the
/// suite is told so (STATUS.md, section 4): keys are records' own identifiers, not led by the tenant; some tables hold rows of no tenant (host-level
/// listeners, cache entries); and its one scope across tenants, <c>system</c>, writes, for the dispatcher's claim, the sweepers and erasure.</summary>
[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public sealed class PrismWorkflowTenancyConformance(PostgresFixture db) : TenancyConformance
{
    private Task<(string Owner, string App)>? _database;

    protected override TenancySchema Schema { get; } = new(PostgreSqlSchema.Name, ["schema_info"])
    {
        TenantLeadsKey = false,
        TenantRequired = false,
        CrossTenantScope = PostgreSqlSchema.SystemScope,
        CrossTenantScopeWrites = true,
    };

    protected override Task SetTenantAsync(DbConnection connection, DbTransaction transaction, string tenant, CancellationToken ct) =>
        SetAsync(connection, transaction, PostgreSqlSchema.TenantSetting, tenant, ct);

    protected override Task SetScopeAsync(DbConnection connection, DbTransaction transaction, string scope, CancellationToken ct) =>
        SetAsync(connection, transaction, PostgreSqlSchema.ScopeSetting, scope, ct);

    // Two tenants with a row of each in every table, written as the stores write them: as the application role, under the tenant's setting.
    protected override async ValueTask<SeededTenants> SeedAsync(CancellationToken ct)
    {
        var (_, app) = await DatabaseAsync();
        var tenants = new SeededTenants("tck-wf-a", "tck-wf-b");
        foreach (var tenant in new[] { tenants.TenantA, tenants.TenantB })
        {
            await using var connection = await OpenRuntimeConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await SetTenantAsync(connection, transaction, tenant, ct);
            foreach (var sql in SeedRows)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                command.Parameters.Add(new NpgsqlParameter { Value = tenant });
                await command.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        return tenants;
    }

    protected override async ValueTask<DbConnection> OpenRuntimeConnectionAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection((await DatabaseAsync()).App);
        await connection.OpenAsync(ct);
        await using var role = new NpgsqlCommand($"SET ROLE {PostgreSqlSchema.ApplicationRole}", connection);
        await role.ExecuteNonQueryAsync(ct);
        return connection;
    }

    private static readonly string[] SeedRows =
    [
        "INSERT INTO prism_workflow.instances (instance_id, tenant_id, workflow_name, workflow_version, status, created_at, updated_at) VALUES ('i-' || $1, $1, 'agent.support', '1', 'Completed', now(), now())",
        "INSERT INTO prism_workflow.events (instance_id, sequence, tenant_id, event_type, payload_json, occurred_at) VALUES ('i-' || $1, 1, $1, 'workflow.started', '{}', now())",
        "INSERT INTO prism_workflow.logs (instance_id, tenant_id, sequence, level, message, logged_at) VALUES ('i-' || $1, $1, 1, 'Information', 'started', now())",
        "INSERT INTO prism_workflow.approvals (approval_id, instance_id, tenant_id, executor_id, state, created_at, expires_at, request_json) VALUES ('a-' || $1, 'i-' || $1, $1, 'turn', 'Pending', now(), now() + interval '1 hour', '{}')",
        "INSERT INTO prism_workflow.approval_decisions (approval_id, decider_key, tenant_id, decision_json) VALUES ('a-' || $1, 'lead', $1, '{}')",
        "INSERT INTO prism_workflow.requests (instance_id, request_id, tenant_id, port_id, state, created_at) VALUES ('i-' || $1, 'r-' || $1, $1, 'input', 'Pending', now())",
        "INSERT INTO prism_workflow.gate_policies (tenant_id, workflow_name, workflow_version, instance_id, executor_id, gate_json) VALUES ($1, 'agent.support', '1', '', 'tool:refund_order', '{}')",
        "INSERT INTO prism_workflow.audit (instance_id, tenant_id, action, actor_id, occurred_at) VALUES ('i-' || $1, $1, 'approval.approve', 'lead', now())",
        "INSERT INTO prism_workflow.audit_records (instance_id, tenant_id, workflow_name, workflow_version, root_kind, root_key, status, attributes_json, opened_utc) VALUES ('i-' || $1, $1, 'claims', '1', 'claim', 'C-7', 'open', '{}', now())",
        "INSERT INTO prism_workflow.audit_record_entries (instance_id, section_kind, entry_key, id, tenant_id, has_key, payload_json, sequence, recorded_utc) VALUES ('i-' || $1, 'inputs', 'claim', gen_random_uuid(), $1, true, '{}', 1, now())",
        "INSERT INTO prism_workflow.subscriptions (subscription_id, kind, topic_filter, tenant_id, on_expiry, created_at) VALUES ('s-' || $1, 'Listen', 'orders.*', $1, 'Continue', now())",
        "INSERT INTO prism_workflow.blobs (uri, instance_id, tenant_id, content, created_at) VALUES ('blob://' || $1, 'i-' || $1, $1, '\\x00'::bytea, now())",
        "INSERT INTO prism_workflow.checkpoints (session_id, checkpoint_id, tenant_id, payload, size_bytes, committed_at) VALUES ('i-' || $1, 'c-' || $1, $1, '\\x00'::bytea, 1, now())",
        "INSERT INTO prism_workflow.cache (key, tenant_id, value_json) VALUES ('k-' || $1, $1, '{}')",
        "INSERT INTO prism_workflow.control_signals (instance_id, tenant_id, action, signalled_at) VALUES ('i-' || $1, $1, 'cancel', now())",
        "INSERT INTO prism_workflow.domain_messages (message_id, topic, tenant_id, message_json, published_at) VALUES ('m-' || $1, 'orders', $1, '{}', now())",
        "INSERT INTO prism_workflow.domain_deliveries (message_id, consumer_group, tenant_id, state, claimed_at) VALUES ('m-' || $1, 'billing', $1, 'Claimed', now())",
    ];

    private Task<(string Owner, string App)> DatabaseAsync() => _database ??= PrismWorkflowOnPostgreSql.CreateDatabaseAsync(db);

    private static async Task SetAsync(DbConnection connection, DbTransaction transaction, string setting, string value, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT set_config($1, $2, true)";
        command.Parameters.Add(new NpgsqlParameter { Value = setting });
        command.Parameters.Add(new NpgsqlParameter { Value = value });
        await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>WP-4.12, <c>RowLevelSecurityTests</c> on the tables of <c>prism_workflow</c>: none with a tenant column lacks forced row-level security
/// or its four policies, and a statement of the application role with no setting sees no row.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class PrismWorkflowRowLevelSecurityTests(PostgresFixture db)
{
    [Fact]
    public async Task No_table_of_prism_workflow_with_a_tenant_column_lacks_forced_row_level_security_or_its_four_policies()
    {
        var (owner, _) = await PrismWorkflowOnPostgreSql.CreateDatabaseAsync(db);

        var missing = await PostgresFixture.ScalarAsync(owner, """
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prism_workflow' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id')
              AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                   OR (SELECT count(DISTINCT p.cmd) FROM pg_policies p WHERE p.schemaname = n.nspname AND p.tablename = c.relname AND p.cmd <> 'ALL') <> 4)
            """);

        missing.Should().Be(0L);
        (await PostgresFixture.ScalarAsync(owner, """
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prism_workflow' AND c.relkind IN ('r', 'p') AND c.relname <> 'schema_info'
            """)).Should().Be((long)(PostgreSqlSchema.Tables.Count - 1), "every table of the schema is one the suite knows");
    }

    [Fact]
    public async Task With_no_setting_the_application_role_sees_no_instance_and_inserts_none()
    {
        var (owner, app) = await PrismWorkflowOnPostgreSql.CreateDatabaseAsync(db);
        await PostgresFixture.ExecuteAsync(owner,
            "INSERT INTO prism_workflow.instances (instance_id, tenant_id, workflow_name, workflow_version, status, created_at, updated_at) VALUES ('i-rls', 'rls', 'agent.support', '1', 'Completed', now(), now())");

        // The runtime login holds prism_workflow_app, whose privileges it inherits; the policies hold every role but the owner's superuser.
        (await PostgresFixture.ScalarAsync(app, "SELECT count(*) FROM prism_workflow.instances")).Should().Be(0L, "a statement in no scope sees no row");
        var insert = () => PostgresFixture.ExecuteAsync(app,
            "INSERT INTO prism_workflow.instances (instance_id, tenant_id, workflow_name, workflow_version, status, created_at, updated_at) VALUES ('i-x', 'nobody', 'w', '1', 'Pending', now(), now())");
        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
    }
}

/// <summary>WP-4.12: the store contract classes of <c>PrismAI.Workflow.Testing</c>, run here against PostgreSQL as an external check that the stores
/// the host stands on pass their own contract (design 02, section 5, rule 1; FLW-1, STO-8). Each case runs in the system scope, as the dispatcher
/// and the sweepers do, and the tenancy contract narrows it case by case; the stores act as Prism AI Workflow's application role.</summary>
[Trait("Category", "Conformance")]
[Trait("Category", "Integration")]
public sealed class PrismWorkflowStoreContractTests(PostgresFixture db)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PostgreSqlWorkflowDatabase? _shared;

    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            void Add<TContract>()
                where TContract : class
            {
                foreach (var name in ContractCase.NamesOf<TContract>())
                {
                    data.Add(typeof(TContract).Name, name);
                }
            }

            Add<InstanceStoreContract>();
            Add<EventStoreContract>();
            Add<LogStoreContract>();
            Add<ApprovalStoreContract>();
            Add<ExternalRequestStoreContract>();
            Add<GatePolicyStoreContract>();
            Add<AuditStoreContract>();
            Add<AuditRecordStoreContract>();
            Add<BlobStoreContract>();
            Add<CheckpointStoreContract>();
            Add<CacheStoreContract>();
            Add<DomainEventSubscriptionStoreContract>();
            Add<ErasureStoreContract>();
            Add<TenancyStoreContract>();
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task The_PostgreSQL_store_keeps_its_contract(string contract, string @case)
    {
        var database = await DatabaseAsync();
        IReadOnlyList<ContractCase> cases = contract switch
        {
            nameof(InstanceStoreContract) => new InstanceStoreContract(c => ValueTask.FromResult<IInstanceStore>(new PostgreSqlInstanceStore(database, c.Clock))).Cases,
            nameof(EventStoreContract) => new EventStoreContract(_ => ValueTask.FromResult<IEventStore>(new PostgreSqlEventStore(database))).Cases,
            nameof(LogStoreContract) => new LogStoreContract(_ => ValueTask.FromResult<ILogStore>(new PostgreSqlLogStore(database))).Cases,
            nameof(ApprovalStoreContract) => new ApprovalStoreContract(_ => ValueTask.FromResult<IApprovalStore>(new PostgreSqlApprovalStore(database))).Cases,
            nameof(ExternalRequestStoreContract) => new ExternalRequestStoreContract(_ => ValueTask.FromResult<IExternalRequestStore>(new PostgreSqlExternalRequestStore(database))).Cases,
            nameof(GatePolicyStoreContract) => new GatePolicyStoreContract(_ => ValueTask.FromResult<IGatePolicyStore>(new PostgreSqlGatePolicyStore(database))).Cases,
            nameof(AuditStoreContract) => new AuditStoreContract(_ => ValueTask.FromResult<IAuditStore>(new PostgreSqlAuditStore(database))).Cases,
            nameof(AuditRecordStoreContract) => new AuditRecordStoreContract(_ => ValueTask.FromResult<IAuditRecordStore>(new PostgreSqlAuditRecordStore(database))).Cases,
            nameof(BlobStoreContract) => new BlobStoreContract(c => ValueTask.FromResult<IBlobStore>(new PostgreSqlBlobStore(database, c.Clock))).Cases,
            nameof(CheckpointStoreContract) => new CheckpointStoreContract(c => ValueTask.FromResult<ICheckpointStore<JsonElement>>(new PostgreSqlCheckpointStore(database, c.Clock))).Cases,
            // The cache's expiry case waits in real time, so the store reads the system clock, as Prism AI Workflow's own suite runs it.
            nameof(CacheStoreContract) => new CacheStoreContract(_ => ValueTask.FromResult<ICacheStore>(new PostgreSqlCacheStore(database, TimeProvider.System))).Cases,
            nameof(DomainEventSubscriptionStoreContract) => new DomainEventSubscriptionStoreContract(_ => ValueTask.FromResult<IDomainEventSubscriptionStore>(new PostgreSqlSubscriptionStore(database))).Cases,
            nameof(ErasureStoreContract) => new ErasureStoreContract(c => ValueTask.FromResult(All(database, c))).Cases,
            nameof(TenancyStoreContract) => new TenancyStoreContract(c => ValueTask.FromResult(All(database, c))).Cases,
            _ => throw new ArgumentOutOfRangeException(nameof(contract), contract, "No such contract."),
        };

        using var scope = TenantScope.BeginSystem("store contract tests");
        await cases.Named(@case).Run();
    }

    private static ContractStores All(PostgreSqlWorkflowDatabase database, StoreContractContext context)
    {
        var checkpoints = new PostgreSqlCheckpointStore(database, context.Clock);
        return new ContractStores
        {
            Instances = new PostgreSqlInstanceStore(database, context.Clock),
            Events = new PostgreSqlEventStore(database),
            Logs = new PostgreSqlLogStore(database),
            Approvals = new PostgreSqlApprovalStore(database),
            Requests = new PostgreSqlExternalRequestStore(database),
            GatePolicies = new PostgreSqlGatePolicyStore(database),
            Audit = new PostgreSqlAuditStore(database),
            AuditRecords = new PostgreSqlAuditRecordStore(database),
            Blobs = new PostgreSqlBlobStore(database, context.Clock),
            Subscriptions = new PostgreSqlSubscriptionStore(database),
            Checkpoints = checkpoints,
            CheckpointMaintenance = checkpoints,
            Cache = new PostgreSqlCacheStore(database, context.Clock),
        };
    }

    // One database with Prism AI Workflow's schema for every case, as the application role reaches it.
    private async Task<PostgreSqlWorkflowDatabase> DatabaseAsync()
    {
        await Gate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (_shared is null)
            {
                var owner = await db.NewDatabaseAsync();
                await PrismWorkflowOnPostgreSql.MigrateWorkflowAsync(owner);
                _shared = new PostgreSqlWorkflowDatabase(new PostgreSqlStoreOptions { ConnectionString = PostgresFixture.AppOf(owner) });
            }

            return _shared;
        }
        finally
        {
            Gate.Release();
        }
    }
}
