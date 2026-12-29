using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Lifecycle;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T4.5: creation (L06, section 6): a workspace is active only when the gateway and Prism-Agents have it, and a failure at each step in
/// turn leaves the saga resumable and then complete.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceProvisioningTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Studio_writes_its_rows_in_one_step_and_the_workspace_waits_for_the_components()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);

        var (operation, created) = await rig.CreateAsync(SagaRig.Acme);

        created.Should().BeTrue();
        operation.Kind.Should().Be("create");
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("provisioning");
        (await rig.ScalarAsync<string>("SELECT role FROM prism_studio.workspace_members WHERE workspace_id = 'acme'")).Should().Be("owner");
        (await rig.ScalarAsync<int>("SELECT version FROM prism_studio.workspace_policies WHERE workspace_id = 'acme'")).Should().Be(1);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND state = 'pending'")).Should().Be(4);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.jobs WHERE queue = 'workspaces' AND workspace_id IS NULL")).Should().Be(1, "the saga's job is the system's");
        rig.Agents.HasTenant(SagaRig.Acme).Should().BeFalse();
    }

    [Fact]
    public async Task A_workspace_is_active_only_when_the_gateway_and_Prism_Agents_have_it()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        rig.Models.Failure = SagaRig.Down("prism-gateway");

        var first = await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct);

        first.Done.Should().BeFalse();
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("provisioning");
        rig.Agents.HasTenant(SagaRig.Acme).Should().BeTrue("Prism-Agents' step does not wait for the gateway's");
        var view = (await rig.Lifecycle.GetAsync(SagaRig.Acme, Ct))!;
        view.Targets.Single(t => t.Target == ProvisioningTargets.Gateway).Should().Match<ProvisioningTargetView>(t => t.State == "failed" && t.Attempts == 1
            && t.LastError!.StartsWith(StudioErrors.PlaneUnavailable, StringComparison.Ordinal));
        view.Targets.Single(t => t.Target == ProvisioningTargets.Agents).State.Should().Be("applied");

        rig.Models.Failure = null;
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();

        (await rig.StateAsync(SagaRig.Acme)).Should().Be("active");
        (await rig.Models.GetSettingsAsync(WorkspaceSaga.SystemPrincipal(SagaRig.Acme, "provisioning"), Ct)).Should().NotBeNull();
        var done = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "create", Ct))!;
        done.State.Should().Be("completed");
        done.Steps.Select(s => s.Step).Should().Equal("studio", "active");
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.workspace.created' AND workspace_id = 'acme'")).Should().Be(1);
        rig.Audit.Records.Should().ContainSingle(r => r.Entry.Action == WorkspaceSaga.CreatedEvent && r.Workspace == SagaRig.Acme);
    }

    [Theory]
    [InlineData("gateway")]
    [InlineData("agents")]
    public async Task A_failure_at_each_step_in_turn_leaves_the_saga_resumable_and_then_complete(string failing)
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        FakePlane plane = failing == "gateway" ? rig.Models : rig.Agents;
        plane.Failure = SagaRig.Down(plane.Component);

        for (var i = 0; i < 3; i++)
        {
            (await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct)).Done.Should().BeFalse();
            rig.Time.Advance(WorkspaceSaga.MaxBackoff);
        }

        (await rig.StateAsync(SagaRig.Acme)).Should().Be("provisioning");
        (await rig.ScalarAsync<int>($"SELECT attempts FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = '{failing}'")).Should().Be(3);

        plane.Failure = null;
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("active");
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND state = 'applied'")).Should().Be(4);
    }

    [Fact]
    public async Task Creating_twice_changes_nothing_and_the_gateway_edit_is_a_no_op_the_second_time()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        var (first, _) = await rig.CreateAsync(SagaRig.Acme);
        await rig.SettleAsync(SagaRig.Acme);

        var (again, created) = await rig.CreateAsync(SagaRig.Acme);
        await rig.ExecuteAsync("UPDATE prism_studio.workspace_provisioning SET state = 'pending', wanted_version = 2 WHERE workspace_id = 'acme'");
        await rig.SettleAsync(SagaRig.Acme);

        created.Should().BeFalse();
        again.Id.Should().Be(first.Id);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_operations")).Should().Be(1);
        (await rig.Models.GetSettingsAsync(WorkspaceSaga.SystemPrincipal(SagaRig.Acme, "provisioning"), Ct))!.Version.Should().Be(1, "the gateway's document was written once");
        (await rig.ScalarAsync<int>("SELECT component_version FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'gateway'")).Should().Be(1);
    }

    [Fact]
    public async Task The_saga_job_carries_the_creation_and_the_periodic_pass_catches_a_lost_one()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        var service = new WorkspaceSagaService(rig.Jobs, new PostgreSqlLeaseStore(rig.Source, rig.Time), rig.Saga, rig.Time, NullLogger<WorkspaceSagaService>.Instance);
        await rig.CreateAsync(SagaRig.Acme);

        (await service.RunOnceAsync(Ct)).Should().Be(1);
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("active");
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.jobs WHERE queue = 'workspaces' AND state = 'done'")).Should().Be(1);

        await rig.CreateAsync(SagaRig.Globex);
        await rig.ExecuteAsync("DELETE FROM prism_studio.jobs WHERE queue = 'workspaces'");
        (await service.SweepAsync(Ct)).Should().Be(1, "the workspace's rows are due");
        (await rig.StateAsync(SagaRig.Globex)).Should().Be("active");
        (await service.SweepAsync(Ct)).Should().Be(0);
    }

    [Fact]
    public async Task A_job_whose_workspace_is_not_done_is_retried_at_the_time_the_saga_names()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        var service = new WorkspaceSagaService(rig.Jobs, new PostgreSqlLeaseStore(rig.Source, rig.Time), rig.Saga, rig.Time, NullLogger<WorkspaceSagaService>.Instance);
        await rig.CreateAsync(SagaRig.Acme);
        rig.Agents.Failure = SagaRig.Down("prism-agents");

        await service.RunOnceAsync(Ct);

        (await rig.ScalarAsync<string>("SELECT state FROM prism_studio.jobs WHERE queue = 'workspaces'")).Should().Be("ready");
        (await rig.ScalarAsync<DateTime>("SELECT available_at FROM prism_studio.jobs WHERE queue = 'workspaces'")).Should().BeAfter(rig.Time.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task The_single_mode_bootstrap_creates_its_workspace_through_the_saga()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        var bootstrap = new SingleWorkspaceBootstrap(new StudioTenancyOptions { Mode = TenancyMode.Single, SingleWorkspace = new WorkspaceId("eval") }, rig.Lifecycle);

        await bootstrap.StartAsync(Ct);
        await bootstrap.StartAsync(Ct);
        await bootstrap.StopAsync(Ct);
        await rig.SettleAsync(new WorkspaceId("eval"));

        (await rig.StateAsync(new WorkspaceId("eval"))).Should().Be("active");
        (await rig.ScalarAsync<Guid>("SELECT user_id FROM prism_studio.workspace_members WHERE workspace_id = 'eval' AND role = 'owner'")).Should().Be(StudioTenancyOptions.ImplicitOwnerId);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspaces")).Should().Be(1);
    }
}

/// <summary>T4.5: deletion (L06, section 6): after it, nothing of the workspace is left in Studio or in a component, another workspace is untouched, a
/// running instance is cancelled before erasure, and a deletion interrupted at each step resumes.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceDeletionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<SagaRig> TwoWorkspacesAsync(PostgreSqlFixture postgres)
    {
        var rig = await SagaRig.CreateAsync(postgres);
        foreach (var workspace in new[] { SagaRig.Acme, SagaRig.Globex })
        {
            await rig.CreateAsync(workspace);
            await rig.SettleAsync(workspace);
            var w = workspace.Value;
            await rig.ExecuteAsync($"""
                INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, owner_user_id, created_at, updated_at)
                VALUES (gen_random_uuid(), '{w}', gen_random_uuid(), gen_random_uuid(), 'support', 'Support', 'chat', gen_random_uuid(), now(), now());
                INSERT INTO prism_studio.sessions (id, workspace_id, app_id, visitor_id, created_at, last_activity_at)
                SELECT gen_random_uuid(), '{w}', id, 'v1', now(), now() FROM prism_studio.apps WHERE workspace_id = '{w}';
                INSERT INTO prism_studio.messages (id, workspace_id, session_id, ordinal, role, text, created_at)
                SELECT gen_random_uuid(), '{w}', id, 1, 'user', 'hello', now() FROM prism_studio.sessions WHERE workspace_id = '{w}';
                INSERT INTO prism_studio.run_links (run_id, workspace_id, component, component_ref, app_id, design_id, artefact_kind, artefact_name, artefact_version,
                    mode, trigger, started_by_kind, started_by, started_at, final_status)
                SELECT 'run_{w}', '{w}', 'agents', 'run_{w}', id, design_id, 'agent', 'support--plain', 'v1', 'live', 'chat', 'user', 'user:ana', now(), 'completed'
                  FROM prism_studio.apps WHERE workspace_id = '{w}';
                INSERT INTO prism_studio.secrets (workspace_id, name, created_by, created_at) VALUES ('{w}', 'api-token', 'user:ana', now());
                INSERT INTO prism_studio.idempotency_records (workspace_id, scope, key, request_hash, created_at, expires_at) VALUES ('{w}', 'runs', 'k1', 'h', now(), now());
                """);
        }

        return rig;
    }

    [Fact]
    public async Task Each_context_binding_gets_the_workspaces_tenant_and_after_a_deletion_nothing_of_it_is_left_in_prism_rag()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        foreach (var workspace in new[] { SagaRig.Acme, SagaRig.Globex })
        {
            foreach (var binding in new[] { "main", "archive" })
            {
                rig.Context.Bind(workspace, binding);
                (await rig.ContextBindings.AddAsync(workspace, new ContextBinding(binding, binding, ContextBindingMode.InProcess), "user:ana", Ct)).Should().BeTrue();
            }

            (await rig.SettleAsync(workspace)).Done.Should().BeTrue();
        }

        rig.Context.Tenants.Should().BeEquivalentTo([(SagaRig.Acme, "main"), (SagaRig.Acme, "archive"), (SagaRig.Globex, "main"), (SagaRig.Globex, "archive")],
            "the target context:<binding> makes the workspace's tenant in each binding's Prism-RAG");
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE target LIKE 'context:%' AND state = 'applied'")).Should().Be(4);

        await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();

        rig.Context.Tenants.Should().BeEquivalentTo([(SagaRig.Globex, "main"), (SagaRig.Globex, "archive")], "nothing of the deleted workspace is left in Prism-RAG");
        rig.Context.Calls.Where(c => c.Member == nameof(IContextPlane.EraseTenantAsync)).Should().OnlyContain(c => c.By.Workspace == SagaRig.Acme && c.By.Kind == PrincipalKind.System);
        var operation = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!;
        operation.Steps.Single(s => s.Step == "context" && s.Outcome == "done").Report.Should().ContainKeys("main", "archive");
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.context_bindings WHERE workspace_id = 'acme'")).Should().Be(0);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.context_bindings WHERE workspace_id = 'globex'")).Should().Be(2);
    }

    [Fact]
    public async Task A_context_erasure_that_fails_leaves_the_deletion_waiting_and_is_tried_again()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        rig.Context.Bind(SagaRig.Acme, "main");
        await rig.ContextBindings.AddAsync(SagaRig.Acme, new ContextBinding("main", "Main", ContextBindingMode.InProcess), "user:ana", Ct);
        await rig.SettleAsync(SagaRig.Acme);
        rig.Context.Failure = SagaRig.Down("prism-rag");

        await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);
        (await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct)).Done.Should().BeFalse();
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("deleting");
        (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!.Steps.Should().Contain(s => s.Step == "context" && s.Outcome == "failed");

        rig.Context.Failure = null;
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        rig.Context.Tenants.Should().BeEmpty();
    }

    [Fact]
    public async Task After_a_deletion_nothing_of_the_workspace_is_left_and_another_is_untouched()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        var before = await CountsAsync(rig, "globex");
        var erased = new CountingErasure();
        rig.Erasures.Add(erased);

        var deletion = await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();

        deletion.IsSuccess.Should().BeTrue();
        var operation = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!;
        operation.State.Should().Be("completed");
        operation.Steps.Where(s => s.Outcome == "done").Select(s => s.Step).Should().Equal(WorkspaceSaga.DeletionSteps);
        operation.Steps.Single(s => s.Step == "studio" && s.Outcome == "done").Report.Should().ContainKey("apps").And.ContainKey("workspaces").And.ContainKey("secrets");
        erased.Erased.Should().Equal(SagaRig.Acme);

        var left = await CountsAsync(rig, "acme");
        left.Where(t => t.Value > 0).Select(t => t.Key).Should().BeEquivalentTo(WorkspaceRows.Kept, "only the deletion's receipt is kept");
        (await CountsAsync(rig, "globex")).Should().BeEquivalentTo(before);
        rig.Agents.HasTenant(SagaRig.Acme).Should().BeFalse();
        rig.Agents.HasTenant(SagaRig.Globex).Should().BeTrue();
        (await rig.Models.GetSettingsAsync(WorkspaceSaga.SystemPrincipal(SagaRig.Acme, "provisioning"), Ct)).Should().BeNull();
        (await rig.Models.GetSettingsAsync(WorkspaceSaga.SystemPrincipal(SagaRig.Globex, "provisioning"), Ct)).Should().NotBeNull();

        var (Workspace, Entry) = rig.Audit.Records.Single(r => r.Entry.Action == "studio.workspace.deleted");
        Workspace.Should().BeNull("the closing record is in the system chain");
        Entry.Details.Should().ContainKeys("runs", "agents", "gateway", "studio");
        var view = (await rig.Lifecycle.GetAsync(SagaRig.Acme, Ct))!;
        view.State.Should().Be("deleted");
        view.Operation!.Id.Should().Be(operation.Id);
    }

    [Fact]
    public async Task The_apps_stop_accepting_requests_when_the_deletion_starts_and_a_second_request_returns_it()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);

        var first = await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);
        var second = await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);

        (await rig.StateAsync(SagaRig.Acme)).Should().Be("deleting");
        (await rig.ScalarAsync<string>("SELECT state FROM prism_studio.apps WHERE workspace_id = 'acme'")).Should().Be("disabled");
        (await rig.ScalarAsync<string>("SELECT state FROM prism_studio.apps WHERE workspace_id = 'globex'")).Should().Be("enabled");
        second.Value.Id.Should().Be(first.Value.Id);
        (await rig.Lifecycle.DeleteAsync(new WorkspaceId("initech"), "user:ana", Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task A_running_instance_is_cancelled_before_erasure()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        rig.Runs.RefusesRunningErasure = true;
        rig.Runs.AddWorkflow(new FakeWorkflow("support--flow", "v1") { ApprovalAssignees = ["group:ops"] });
        var member = new Principal(SagaRig.Acme, "user:ana", PrincipalKind.User);
        var started = await rig.Runs.StartAsync(member, new FlowRunStart("support--flow", "v1", RunId.New(rig.Time)), Ct);
        (await rig.Runs.GetAsync(member, started.InstanceId, Ct))!.Status.Should().NotBe("Cancelled");
        await rig.ExecuteAsync($"""
            INSERT INTO prism_studio.run_links (run_id, workspace_id, component, component_ref, design_id, artefact_kind, artefact_name, artefact_version,
                mode, trigger, started_by_kind, started_by, started_at)
            VALUES ('run_flow', 'acme', 'workflow', '{started.InstanceId}', gen_random_uuid(), 'workflow', 'support--flow', 'v1', 'live', 'api', 'user', 'user:ana', now())
            """);

        await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();

        var operation = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!;
        operation.State.Should().Be("completed");
        operation.Steps.Single(s => s.Step == "runs" && s.Outcome == "done").Detail.Should().Be("1 instance(s) cancelled.");
        operation.Steps.Should().NotContain(s => s.Step == "runs" && s.Outcome == "failed", "the erasure came after the cancellation");
    }

    [Theory]
    [InlineData("runs")]
    [InlineData("agents")]
    [InlineData("gateway")]
    public async Task A_deletion_interrupted_at_each_step_resumes(string step)
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        FakePlane plane = step switch { "runs" => rig.Runs, "agents" => rig.Agents, _ => rig.Models };
        plane.Failure = SagaRig.Down(plane.Component);
        await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);

        (await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct)).Done.Should().BeFalse();

        var stopped = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!;
        stopped.State.Should().Be("running");
        stopped.Steps[^1].Should().Match<OperationStep>(s => s.Step == step && s.Outcome == "failed");
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("deleting");

        plane.Failure = null;
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!.State.Should().Be("completed");
        (await rig.StateAsync(SagaRig.Acme)).Should().BeNull();
    }

    [Fact]
    public async Task Prism_Agents_deletion_is_followed_to_its_end()
    {
        await using var rig = await TwoWorkspacesAsync(postgres);
        rig.Agents.DeletionsWait = true;
        await rig.Lifecycle.DeleteAsync(SagaRig.Acme, "user:ana", Ct);

        var waiting = await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct);
        await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct);

        waiting.RetryAt.Should().Be(rig.Time.GetUtcNow() + WorkspaceSaga.OperationPoll);
        var operation = (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "delete", Ct))!;
        operation.Steps.Where(s => s.Step == "agents").Select(s => s.Outcome).Should().Equal(["requested", "waiting"], "a wait is recorded once");
        rig.Agents.Operations.Should().ContainSingle("the deletion is requested once");
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("deleting", "nothing after Prism-Agents' step has run");

        rig.Agents.CompleteOperations();
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        (await rig.StateAsync(SagaRig.Acme)).Should().BeNull();
    }

    private static async Task<Dictionary<string, long>> CountsAsync(SagaRig rig, string workspace)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var read = new NpgsqlCommand("""
            SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
               AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped)
            """, connection))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var table in tables)
        {
            await using var count = new NpgsqlCommand($"SELECT count(*) FROM prism_studio.\"{table}\" WHERE workspace_id = @w", connection);
            count.Parameters.AddWithValue("w", workspace);
            counts[table] = (long)(await count.ExecuteScalarAsync(Ct))!;
        }

        await using (var own = new NpgsqlCommand("SELECT count(*) FROM prism_studio.workspaces WHERE id = @w", connection))
        {
            own.Parameters.AddWithValue("w", workspace);
            counts["workspaces"] = (long)(await own.ExecuteScalarAsync(Ct))!;
        }

        return counts;
    }

    private sealed class CountingErasure : IWorkspaceErasure
    {
        public List<WorkspaceId> Erased { get; } = [];

        public string Name => "secrets";

        public ValueTask<long> EraseAsync(WorkspaceId workspace, CancellationToken ct)
        {
            Erased.Add(workspace);
            return ValueTask.FromResult(1L);
        }
    }
}

/// <summary>T4.5: suspension by an operator suspends the tenant in Prism-Agents as well.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceSuspensionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Suspending_and_resuming_reach_Prism_Agents()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.SettleAsync(SagaRig.Acme);

        (await rig.Lifecycle.SuspendAsync(SagaRig.Acme, "unpaid invoice", "operator:olu", Ct)).IsSuccess.Should().BeTrue();
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();

        (await rig.StateAsync(SagaRig.Acme)).Should().Be("suspended");
        rig.Agents.IsSuspended(SagaRig.Acme).Should().BeTrue();
        rig.Audit.Records.Should().Contain(r => r.Entry.Action == "studio.workspace.suspended");
        (await rig.Lifecycle.SuspendAsync(SagaRig.Acme, "again", "operator:olu", Ct)).Error!.Code.Should().Be(StudioErrors.WorkspaceNotActive);

        (await rig.Lifecycle.ResumeAsync(SagaRig.Acme, "operator:olu", Ct)).IsSuccess.Should().BeTrue();
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        (await rig.StateAsync(SagaRig.Acme)).Should().Be("active");
        rig.Agents.IsSuspended(SagaRig.Acme).Should().BeFalse();
        rig.Audit.Records.Should().Contain(r => r.Entry.Action == "studio.workspace.resumed");
    }

    [Fact]
    public async Task A_component_that_is_down_leaves_the_suspension_running_until_it_answers()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.SettleAsync(SagaRig.Acme);
        rig.Agents.Failure = SagaRig.Down("prism-agents");

        await rig.Lifecycle.SuspendAsync(SagaRig.Acme, "unpaid invoice", "operator:olu", Ct);
        (await rig.Saga.AdvanceAsync(SagaRig.Acme, Ct)).Done.Should().BeFalse();
        (await rig.Lifecycle.LatestAsync(SagaRig.Acme, "suspend", Ct))!.State.Should().Be("running");

        rig.Agents.Failure = null;
        (await rig.SettleAsync(SagaRig.Acme)).Done.Should().BeTrue();
        rig.Agents.IsSuspended(SagaRig.Acme).Should().BeTrue();
    }
}

/// <summary>T4.5: the isolation suite against <c>prism_studio</c> (SUITE-SEC-1): with two workspaces provisioned, every table with a workspace
/// column shows a workspace's scope its own rows and none of the other's, and refuses a row written for the other.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class IsolationTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_workspace_reads_and_writes_nothing_of_another_in_any_table()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        foreach (var workspace in new[] { SagaRig.Acme, SagaRig.Globex })
        {
            await rig.CreateAsync(workspace);
            await rig.SettleAsync(workspace);
        }

        var tables = new List<string>();
        await using (var tx = await rig.Source.BeginForAsync(SagaRig.Globex, Ct))
        {
            await using var read = tx.Command("""
                SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                 WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p')
                   AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped)
                """);
            await using var reader = await read.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        tables.Should().Contain(["workspace_policies", "workspace_provisioning", "workspace_operations", "workspace_members"]);
        foreach (var table in tables)
        {
            var total = await rig.ScalarAsync<long>($"SELECT count(*) FROM prism_studio.\"{table}\" WHERE workspace_id = 'acme'");
            await using var tx = await rig.Source.BeginForAsync(SagaRig.Globex, Ct);
            await using var count = tx.Command($"SELECT count(*) FILTER (WHERE workspace_id = 'acme'), count(*) FILTER (WHERE workspace_id <> 'globex') FROM prism_studio.\"{table}\"");
            await using var reader = await count.ExecuteReaderAsync(Ct);
            await reader.ReadAsync(Ct);
            (reader.GetInt64(0), reader.GetInt64(1)).Should().Be((0L, 0L), $"globex sees nothing of acme's {total} row(s) in {table}");
        }

        await using (var tx = await rig.Source.BeginForAsync(SagaRig.Globex, Ct))
        {
            await using var forge = tx.Command("UPDATE prism_studio.workspace_policies SET version = 99 WHERE workspace_id = 'acme'");
            (await forge.ExecuteNonQueryAsync(Ct)).Should().Be(0);
        }

        await using (var tx = await rig.Source.BeginForAsync(SagaRig.Globex, Ct))
        {
            await using var forge = tx.Command("INSERT INTO prism_studio.workspace_operations (id, workspace_id, kind, requested_by, created_at, updated_at) VALUES (gen_random_uuid(), 'acme', 'delete', 'x', now(), now())");
            await FluentActions.Awaiting(() => forge.ExecuteNonQueryAsync(Ct)).Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "42501");
        }

        (await rig.StateAsync(SagaRig.Acme)).Should().Be("active");
    }
}
