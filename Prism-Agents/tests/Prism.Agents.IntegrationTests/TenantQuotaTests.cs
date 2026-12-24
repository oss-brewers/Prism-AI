using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using QuotaKind = Prism.Agents.Storage.QuotaKind;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.4: the quota on concurrent runs on PostgreSQL (design 09, section 3; TEN-6): the counter in <c>quota_usage</c>, taken by one
/// conditional statement in <c>create_run</c> and moved by the trigger <c>runs_concurrent_count</c>, admits up to its limit under contention; a
/// run that ends, parks or is deleted frees its slot; a slot left behind is reclaimed by <see cref="QuotaReconciler"/>; a quota of Prism Gateway's
/// that runs out during a run ends it with <c>quota.exhausted</c>.</summary>
[Trait("Category", "Integration")]
public sealed class TenantQuotaTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_quota_admits_up_to_its_limit_and_refuses_the_next_with_quota_exceeded()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 2), Ct);

        await host.Runner.StartAsync(Request(), Ct);
        await host.Runner.StartAsync(Request(), Ct);
        var third = async () => await host.Runner.StartAsync(Request(), Ct);

        var refusal = (await third.Should().ThrowAsync<RunRefusedException>()).Which.Error;
        (refusal.Code, refusal.RetryAfter, refusal.Metadata!["quota"], refusal.Metadata["limit"], refusal.Metadata["used"])
            .Should().Be((AgentErrorCodes.QuotaExceeded, TimeSpan.Zero, (object)"concurrent_runs", (object)2L, (object)2));
        (await UsedAsync(owner, host)).Should().Be(2);
        (await stores.Runs.ListAsync(host.Tenant, new RunQuery(), Ct)).Items.Should().HaveCount(2, "a refused start creates nothing");
    }

    [Fact]
    public async Task A_finished_run_frees_a_slot_and_so_does_a_parked_one()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("refunded");
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("Done."), ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"),
            ScriptedSteps.Answer("Refunded."), ScriptedSteps.Answer("Also done.")], tool: refund);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 1), Ct);

        (await host.Runner.RunAsync(Request(), Ct)).Status.Should().Be(RunStatus.Completed, "its step commit ended it, and released its slot");
        (await UsedAsync(owner, host)).Should().Be(0);
        var parked = await host.Runner.StartAsync(Request("Refund 42."), Ct);
        var state = await WaitForAsync(host, parked, RunStatus.WaitingForApproval);
        (await UsedAsync(owner, host)).Should().Be(0, "a parked run holds nothing");
        var meanwhile = await host.Runner.RunAsync(Request(), Ct);
        await parked.DecideAsync(state.Pending[0].RequestId, ApprovalOutcome.Approve("user:ana"), Ct);

        meanwhile.Status.Should().Be(RunStatus.Completed, "the parked run left its slot free");
        (await parked.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed, "its resumption was not refused");
        (await UsedAsync(owner, host)).Should().Be(0);
    }

    [Fact]
    public async Task One_hundred_concurrent_starts_at_a_limit_of_ten_admit_exactly_ten()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 10), Ct);

        var starts = await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(async () =>
        {
            try
            {
                return (await host.Runner.StartAsync(Request($"Question {i}"), Ct)).Id.Value;
            }
            catch (RunRefusedException e) when (e.Error.Code == AgentErrorCodes.QuotaExceeded)
            {
                return null;
            }
        }, Ct)));

        starts.Count(s => s is not null).Should().Be(10);
        (await stores.Runs.ListAsync(host.Tenant, new RunQuery { Limit = 200 }, Ct)).Items.Should().HaveCount(10);
        (await UsedAsync(owner, host)).Should().Be(10);
    }

    [Fact]
    public async Task A_crashed_runs_slot_is_reclaimed()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 2), Ct);
        var kept = await host.Runner.StartAsync(Request(), Ct);
        var gone = await host.Runner.StartAsync(Request(), Ct);

        // A slot left behind: the run ended by a write that bypassed the trigger (as a restore or a manual repair would), its slot still taken.
        await PostgresFixture.ExecuteAsync(owner, "ALTER TABLE prism_agents.runs DISABLE TRIGGER runs_concurrent_count");
        await PostgresFixture.ExecuteAsync(owner, "UPDATE prism_agents.runs SET status = 'failed', end_reason = 'HostFailed' WHERE id = $1", gone.Id.Value);
        await PostgresFixture.ExecuteAsync(owner, "ALTER TABLE prism_agents.runs ENABLE TRIGGER runs_concurrent_count");
        var refused = async () => await host.Runner.StartAsync(Request(), Ct);
        await refused.Should().ThrowAsync<RunRefusedException>();

        var reconciled = await stores.Quotas.ReconcileAllAsync(Ct);
        var again = await stores.Quotas.ReconcileAsync(host.Tenant, Ct);

        reconciled.Should().ContainSingle().Which.Should().Be(new QuotaReconciliation(host.Tenant, 2, 1));
        again.Changed.Should().BeFalse();
        (await host.Runner.StartAsync(Request(), Ct)).Id.Should().NotBe(kept.Id, "the reclaimed slot admits a start");
        (await UsedAsync(owner, host)).Should().Be(2);
    }

    [Fact]
    public async Task The_deployments_default_applies_to_a_tenant_without_a_limit_of_its_own()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true, defaultLimit: 1, ceiling: 2);

        await host.Runner.StartAsync(Request(), Ct);
        var second = async () => await host.Runner.StartAsync(Request(), Ct);

        (await second.Should().ThrowAsync<RunRefusedException>()).Which.Error.Metadata!["limit"].Should().Be(1L);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 2), Ct);
        await host.Runner.StartAsync(Request(), Ct);
    }

    [Fact]
    public async Task A_tenant_administrator_cannot_raise_the_limit_above_the_deployments_ceiling_and_the_attempt_is_audited()
    {
        // WP-9.4, R-3 (the owner's decision of 2026-12-24), on PostgreSQL: the administration refuses a limit above the ceiling, writes nothing
        // to tenant_quotas, and appends the denial to the tenant's chain; a limit within it is written and applied.
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true, defaultLimit: 1, ceiling: 2);
        var admin = host.Services.GetRequiredService<Tenancy.ITenantAdministration>();
        var caller = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "admin-ana")], "test"));

        await admin.UpdateQuotasAsync(caller, host.Tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 2)], Ct);
        var above = async () => await admin.UpdateQuotasAsync(caller, host.Tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 500)], Ct);

        (await above.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);
        (await PostgresFixture.ScalarAsync(owner, "SELECT limit_value FROM prism_agents.tenant_quotas WHERE tenant_id = $1", host.Tenant.Value)).Should().Be(2L);
        var denied = await stores.Audit.ReadAsync(host.Tenant, AuditRange.All, Ct).Where(r => r.Action == Audit.AuditActions.QuotaChange).ToListAsync(Ct);
        denied.Select(r => r.Outcome).Should().Equal(Audit.AuditOutcomes.Succeeded, Audit.AuditOutcomes.Denied);
        (await stores.Audit.VerifyAsync(host.Tenant, AuditRange.All, Ct)).Intact.Should().BeTrue("the denial is a record of the chain");
        await host.Runner.StartAsync(Request(), Ct);
        await host.Runner.StartAsync(Request(), Ct);
        var third = async () => await host.Runner.StartAsync(Request(), Ct);
        (await third.Should().ThrowAsync<RunRefusedException>()).Which.Error.Metadata!["limit"].Should().Be(2L);
    }

    [Fact]
    public async Task A_limit_stored_above_the_ceiling_is_applied_as_the_ceiling()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        await using var host = await HostAsync(stores, [ScriptedSteps.Answer("unused")], idle: true, ceiling: 1);
        await stores.Tenants.WriteQuotaAsync(host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 40), Ct);

        await host.Runner.StartAsync(Request(), Ct);
        var second = async () => await host.Runner.StartAsync(Request(), Ct);

        (await second.Should().ThrowAsync<RunRefusedException>()).Which.Error.Metadata!["limit"].Should().Be(1L);
        (await stores.Runs.ListAsync(host.Tenant, new RunQuery(), Ct)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task A_gateway_quota_that_runs_out_during_a_run_ends_it_with_quota_exhausted()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped");
        await using var host = await HostAsync(stores, [ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1").WithUsage(900, 200), ScriptedSteps.Answer("unused")],
            tool: find, gateway: g => g.WithQuota(TenantDefault, new TenantQuotas { TokensPerDay = 1_000 }));

        var result = await host.Runner.RunAsync(Request(), Ct);

        (result.Status, result.EndReason, result.Error!.Code, result.Steps).Should().Be((RunStatus.Failed, RunEndReason.QuotaExhausted, AgentErrorCodes.QuotaExhausted, 1));
        (await stores.Runs.GetAsync(host.Tenant, result.Run, Ct))!.EndReason.Should().Be(RunEndReason.QuotaExhausted);
    }

    private const string TenantDefault = "default";

    private static RunRequest Request(string text = "Where is my order 42?") => new() { Agent = "support", Input = [new ChatMessage(ChatRole.User, text)] };

    private static async Task<long> UsedAsync(string owner, AgentTestHost host) =>
        (long)(await PostgresFixture.ScalarAsync(owner, "SELECT coalesce(max(used), 0) FROM prism_agents.quota_usage WHERE tenant_id = $1 AND kind = 'concurrent_runs'", host.Tenant.Value))!;

    private static async Task<RunHostState> WaitForAsync(AgentTestHost host, RunHandle handle, RunStatus status)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        var runHost = host.Services.GetRequiredService<IRunHost>();
        var runs = host.Services.GetRequiredService<IRunStore>();
        while (true)
        {
            // The host's state moves first and the run's record follows it (the projection); the counter in quota_usage moves with the record.
            if (await runHost.GetStateAsync(handle.Tenant, handle.Id, patience.Token) is { } state && state.Status == status
                && (await runs.GetAsync(handle.Tenant, handle.Id, patience.Token))?.Status == status)
            {
                return state;
            }

            await Task.Delay(10, patience.Token);
        }
    }

    private static Task<AgentTestHost> HostAsync(PostgreSqlStores stores, ScriptedResponse[] script, bool idle = false, FakeTool? tool = null, int? defaultLimit = null,
        Action<GatewayTestHost.Builder>? gateway = null, int? ceiling = null)
    {
        tool ??= new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped");
        var builder = AgentTestHost.Create()
            .WithModel("helper", script)
            .WithTool(tool)
            .WithAgent("support", a =>
            {
                a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                    .AddTool(tool, tool.Name == "refund_order" ? ToolRisk.StateChanging : ToolRisk.ReadOnly);
                if (tool.Name == "refund_order")
                {
                    a.RequireApproval(r => r.ForTool(tool.Name).AssignTo("group:support-leads"));
                }
            })
            .WithOptions(o => (o.Quotas.DefaultConcurrentRuns, o.Quotas.MaxConcurrentRuns) = (defaultLimit, ceiling))
            .WithServices(s =>
            {
                s.AddSingleton(stores.Runs);
                s.AddSingleton(stores.Journal);
                s.AddSingleton(stores.Sessions);
                s.AddSingleton(stores.Tenants);
                s.AddSingleton(stores.Audit);
                s.AddSingleton(stores.Files);
                s.AddSingleton(stores.AgentVersions);
                s.AddSingleton<Security.IPermissionAuthorizer>(new SettingsAuthorizer());
                if (idle)
                {
                    s.AddSingleton<IRunHost>(new IdleHost());
                }
            });
        if (gateway is not null)
        {
            builder.WithModelGateway(gateway);
        }

        return builder.BuildAsync(Ct);
    }

    // A tenant administrator's grants: the tenant's settings and quotas, and nothing of the operator's.
    private sealed class SettingsAuthorizer : Security.IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(System.Security.Claims.ClaimsPrincipal caller, Tenancy.TenantId tenant, string permission, Security.ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(permission is Security.Permissions.SettingsRead or Security.Permissions.SettingsWrite);
    }

    // A run host that takes every start and runs nothing, so that admitted runs stay pending and hold their slots.
    private sealed class IdleHost : IRunHost
    {
        public RunHostDescriptor Descriptor { get; } = new("idle", Durable: false, RunHostCapabilities.None);

        public ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct) => ValueTask.FromResult(new RunHostStart(false, "idle/" + request.Run));

        public ValueTask AnswerAsync(Tenancy.TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask CancelAsync(Tenancy.TenantId tenant, RunId run, string? reason, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask SuspendAsync(Tenancy.TenantId tenant, RunId run, string? reason, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask ResumeAsync(Tenancy.TenantId tenant, RunId run, string? reason, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<RunHostState?> GetStateAsync(Tenancy.TenantId tenant, RunId run, CancellationToken ct) => ValueTask.FromResult<RunHostState?>(null);

        public IAsyncEnumerable<RunHostEvent> ReadEventsAsync(Tenancy.TenantId tenant, RunId run, long afterSequence, bool follow, CancellationToken ct) =>
            AsyncEnumerable.Empty<RunHostEvent>();

        public ValueTask EraseAsync(Tenancy.TenantId tenant, RunId run, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask EraseTenantAsync(Tenancy.TenantId tenant, CancellationToken ct) => ValueTask.CompletedTask;
    }
}
