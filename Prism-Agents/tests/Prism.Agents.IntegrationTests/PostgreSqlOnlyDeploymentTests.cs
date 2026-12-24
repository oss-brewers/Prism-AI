using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Lifecycle;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Workflows.Core;
using Prism.Workflows.Stores.PostgreSql;
using static Prism.Agents.IntegrationTests.PrismWorkflowOnPostgreSql;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-4.12, <c>PostgreSqlOnlyDeploymentTests</c> (design 02, section 5; design 08, section 3.1; STO-3, FLW-3): the whole runtime, with the
/// durable host, runs on one PostgreSQL database and no other service: a run that calls a tool behind an approval parks, is decided and completes,
/// and every record of it is in <c>prism_agents</c> or <c>prism_workflow</c>; the two schemas are migrated by one owner's connection, each owned by
/// its owner role, and the runtime login holds each application role and neither owner role.</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlOnlyDeploymentTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_whole_runtime_with_the_durable_host_runs_on_one_PostgreSQL_database_and_no_other_service()
    {
        var (owner, app) = await CreateDatabaseAsync(db);
        var refund = Refund();
        await using var models = await ModelsAsync(ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded."));
        await using var process = await PostgreSqlWorkflowProcess.StartAsync(app, "a", models, Support(refund));

        var handle = await StartRunAsync(process);
        var request = (await ParkedAsync(process, handle.Id)).Pending.Single();
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("lead"), Ct);
        var result = await handle.WaitAsync(Ct);

        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Refunded."));
        refund.Calls.Should().ContainSingle();
        var instances = process.Services.GetRequiredService<IInstanceStore>();
        instances.GetType().Name.Should().Be("VersionElsewhereInstanceStore", "the host decorates the instance store for rolling upgrades (WP-9.3), and nothing else does");
        Undecorated(instances).Should().BeOfType<PostgreSqlInstanceStore>("Prism AI Workflow keeps its instances in PostgreSQL, behind the decorator");
        process.Services.GetRequiredService<IEventStore>().Should().BeOfType<PostgreSqlEventStore>("and its events");
        process.Services.GetRequiredService<Prism.Workflows.Abstractions.IMessagingAdapter>().GetType().Name.Should().Be("PostgreSqlMessagingAdapter", "and signals through PostgreSQL");
        var instance = (string)(await PostgresFixture.ScalarAsync(owner, "SELECT host_ref FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", Tenant.Value, handle.Id.Value))!;
        (await InstanceStatusAsync(owner, instance, nameof(Prism.Workflows.Abstractions.InstanceStatus.Completed)))
            .Should().Be(nameof(Prism.Workflows.Abstractions.InstanceStatus.Completed), "the run is an instance in prism_workflow, of the run's tenant");
        foreach (var table in new[] { "events", "checkpoints", "approvals", "approval_decisions" })
        {
            ((long)(await PostgresFixture.ScalarAsync(owner, $"SELECT count(*) FROM prism_workflow.{table} WHERE tenant_id = $1", Tenant.Value))!)
                .Should().BePositive($"the run's {table} are in prism_workflow under its tenant");
        }
    }

    // The store a decorator of the host wraps (its non-public Inner), down to the one that keeps the instances.
    private static IInstanceStore Undecorated(IInstanceStore store)
    {
        while (store.GetType().GetProperty("Inner", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            ?.GetValue(store) is IInstanceStore inner)
        {
            store = inner;
        }

        return store;
    }

    // The run ends when its last step commits; Prism AI Workflow marks the instance completed once the workflow's last executor has returned, a
    // moment later, so the status is read until it arrives or the test's patience runs out.
    private static async Task<object?> InstanceStatusAsync(string owner, string instance, string expected)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var status = await PostgresFixture.ScalarAsync(owner, "SELECT status FROM prism_workflow.instances WHERE tenant_id = $1 AND instance_id = $2", Tenant.Value, instance);
            if (Equals(status, expected) || patience.IsCancellationRequested)
            {
                return status;
            }

            await Task.Delay(20, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Two_schemas_one_owners_connection_and_one_runtime_login_that_holds_each_application_role()
    {
        var (owner, _) = await db.NewMigratedDatabaseAsync();

        var applied = await MigrateWorkflowAsync(owner);

        applied.Should().ContainKey("prism_workflow").WhoseValue.Should().NotBeEmpty("the tool's migration seam applied Prism AI Workflow's scripts");
        (await MigrateWorkflowAsync(owner))["prism_workflow"].Should().BeEmpty("a second migration finds the schema current");
        (await PostgresFixture.ScalarAsync(owner, """
            SELECT string_agg(nspname || '=' || pg_get_userbyid(nspowner), ',' ORDER BY nspname) FROM pg_namespace WHERE nspname IN ('prism_agents', 'prism_workflow')
            """)).Should().Be("prism_agents=prism_agents_owner,prism_workflow=prism_workflow_owner", "each schema belongs to its owner role");
        (await PostgresFixture.ScalarAsync(owner, $"""
            SELECT pg_has_role('{PostgresFixture.AppLogin}', 'prism_agents_app', 'MEMBER')::text || pg_has_role('{PostgresFixture.AppLogin}', 'prism_workflow_app', 'MEMBER')::text
                || pg_has_role('{PostgresFixture.AppLogin}', 'prism_agents_owner', 'MEMBER')::text || pg_has_role('{PostgresFixture.AppLogin}', 'prism_workflow_owner', 'MEMBER')::text
                || (SELECT rolbypassrls OR rolsuper FROM pg_roles WHERE rolname = '{PostgresFixture.AppLogin}')::text
            """)).Should().Be("truetruefalsefalsefalse", "the runtime login holds both application roles, neither owner role, and cannot bypass row-level security");
        (await PostgresFixture.ScalarAsync(owner, "SELECT max(version) FROM prism_workflow.schema_info")).Should().Be(PostgreSqlSchema.CurrentVersion);
    }
}

/// <summary>WP-4.12, the cases of WP-4.4's <c>TwoInstanceTests</c> on PostgreSQL stores and messaging (STA-2, NFR-SCL-1): a run parked by one
/// process is decided through, and resumed by, another, and a process stopped in a run's wait leaves it to the other.</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlTwoInstanceTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_parked_by_one_process_is_decided_through_and_resumed_by_the_other_after_the_first_stops()
    {
        var (_, app) = await CreateDatabaseAsync(db);
        var refund = Refund();
        await using var models = await ModelsAsync(ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded by b."));
        await using var first = await PostgreSqlWorkflowProcess.StartAsync(app, "a", models, Support(refund));
        await using var second = await PostgreSqlWorkflowProcess.StartAsync(app, "b", models, Support(refund));

        var handle = await StartRunAsync(first);
        var request = (await ParkedAsync(first, handle.Id)).Pending.Single();
        (await ParkedAsync(second, handle.Id)).Pending.Should().ContainSingle(p => p.RequestId == request.RequestId, "both processes read one database");
        await first.StopAsync();

        var attached = await second.Services.GetRequiredService<IAgentRunner>().AttachAsync(Tenant, handle.Id, Ct);
        await attached.DecideAsync(request.RequestId, ApprovalOutcome.Approve("lead"), Ct);
        var ended = await StateAsync(second, handle.Id, s => s.Status is RunStatus.Completed or RunStatus.Failed);

        ended.Status.Should().Be(RunStatus.Completed);
        refund.Calls.Should().ContainSingle("the approved call ran once, on the second process");
        (await second.Services.GetRequiredService<IRunStore>().GetAsync(Tenant, handle.Id, Ct))!.Output.Should().Be("Refunded by b.");
    }
}

/// <summary>WP-4.12, the PostgreSQL half of <c>DeletionCompletenessTests</c> on the durable host (design 02, sections 5 and 10; MEM-6, TEN-8,
/// FLW-6): after a tenant's deletion, no table of <c>prism_workflow</c> holds a row of the tenant, and after a run's deletion none holds a row of
/// its instance.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class PostgreSqlDeletionCompletenessTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Security.Claims.ClaimsPrincipal Admin = new(new System.Security.Claims.ClaimsIdentity(
        [new System.Security.Claims.Claim("sub", "admin"), new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "admin")], "test"));

    [Fact]
    public async Task A_deleted_tenant_leaves_no_row_in_any_table_of_prism_workflow()
    {
        var (owner, app) = await CreateDatabaseAsync(db);
        await using var models = await ModelsAsync(ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded."));
        await using var process = await PostgreSqlWorkflowProcess.StartAsync(app, "a", models, Support(Refund()), o => o.Tenancy.DeletionGrace = TimeSpan.Zero,
            s => s.AddSingleton<IPermissionAuthorizer>(new GrantAll()));
        var handle = await StartRunAsync(process);
        var request = (await ParkedAsync(process, handle.Id)).Pending.Single();
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("lead"), Ct);
        await handle.WaitAsync(Ct);
        (await RowsOfTenantAsync(owner)).Should().BePositive("the run left rows in prism_workflow");

        await process.Services.GetRequiredService<ITenantAdministration>().RequestDeletionAsync(Admin, Tenant, Ct);
        (await RetentionService.Create(process.Services).RunOnceAsync(Ct)).DeletionsCompleted.Should().Be(1);

        (await RowsOfTenantAsync(owner)).Should().Be(0, "no table of prism_workflow holds a row of the deleted tenant");
    }

    [Fact]
    public async Task A_deleted_run_leaves_no_row_of_its_instance_in_prism_workflow()
    {
        var (owner, app) = await CreateDatabaseAsync(db);
        await using var models = await ModelsAsync(ScriptedSteps.Answer("Done."));
        await using var process = await PostgreSqlWorkflowProcess.StartAsync(app, "a", models, Support(Refund()), services: s => s.AddSingleton<IPermissionAuthorizer>(new GrantAll()));
        var handle = await StartRunAsync(process, "Hello.");
        await handle.WaitAsync(Ct);
        var instance = (string)(await PostgresFixture.ScalarAsync(owner, "SELECT host_ref FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", Tenant.Value, handle.Id.Value))!;

        await process.Services.GetRequiredService<ITenantAdministration>().DeleteRunAsync(Admin, Tenant, handle.Id, Ct);

        foreach (var table in new[] { "instances", "events", "logs", "approvals", "requests", "checkpoints", "blobs" })
        {
            var column = table == "checkpoints" ? "session_id" : "instance_id";
            ((long)(await PostgresFixture.ScalarAsync(owner, $"SELECT count(*) FROM prism_workflow.{table} WHERE {column} = $1", instance))!)
                .Should().Be(0, $"no row of {table} names the deleted run's instance");
        }
    }

    // The rows of the tenant in every table of prism_workflow that carries a tenant, read as the server's superuser, whom row-level security does
    // not hold.
    private static async Task<long> RowsOfTenantAsync(string owner)
    {
        var total = 0L;
        foreach (var table in PostgreSqlSchema.Tables.Where(t => t != "schema_info"))
        {
            total += (long)(await PostgresFixture.ScalarAsync(owner, $"SELECT count(*) FROM prism_workflow.{table} WHERE tenant_id = $1", Tenant.Value))!;
        }

        return total;
    }

    private sealed class GrantAll : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(System.Security.Claims.ClaimsPrincipal caller, Tenancy.TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(true);
    }
}
