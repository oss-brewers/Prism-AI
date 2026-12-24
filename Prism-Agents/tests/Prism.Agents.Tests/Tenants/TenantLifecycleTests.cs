using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Diagnostics;
using Prism.Agents.Lifecycle;
using Prism.Agents.Memory;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.10, <c>TenantLifecycleTests</c> (design 09, section 5; design 02, section 10; TEN-8), on the in-process host and the in-memory
/// stores: create, suspend, resume, request deletion, delete; a suspended tenant starts nothing; a deletion within its grace period can be
/// withdrawn; one past its deadline is reported as overdue; a deletion that fails goes on from the part it did not do.</summary>
[Trait("Category", "Component")]
public sealed class TenantLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_suspended_tenant_starts_nothing_and_resuming_it_lifts_the_refusal()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var acme = await rig.TenantAsync("acme");
        var caller = LifecycleRig.Caller(acme);

        await rig.Admin.SuspendAsync(caller, acme, "unpaid invoice", Ct);
        var refused = async () => await rig.Host.Runner.StartAsync(Request(acme), Ct);
        (await refused.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantSuspended);
        (await rig.Tenants.GetAsync(acme, Ct))!.Status.Should().Be(TenantStatus.Suspended);

        await rig.Admin.ResumeAsync(caller, acme, Ct);
        var handle = await rig.Host.Runner.StartAsync(Request(acme), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);

        var actions = (await rig.AuditOfAsync(acme)).Select(r => r.Action).ToList();
        actions.Should().ContainInOrder(AuditActions.TenantSuspend, AuditActions.TenantResume);
        (await rig.AuditOfAsync(acme)).Where(r => r.Action is AuditActions.TenantSuspend or AuditActions.TenantResume).SelectMany(r => r.Details.Values)
            .Should().NotContain(v => v.Contains("unpaid", StringComparison.Ordinal), "the reason is the caller's text, which the record does not keep");
    }

    [Fact]
    public async Task A_deletion_marks_the_tenant_starts_nothing_and_can_be_withdrawn_within_its_grace_period()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => { o.Tenancy.DeletionGrace = TimeSpan.FromDays(7); o.Tenancy.DeletionDeadline = TimeSpan.FromDays(30); }));
        var acme = await rig.TenantAsync("acme");
        var caller = LifecycleRig.Caller(acme);
        await rig.Admin.SuspendAsync(caller, acme, "first", Ct);
        var requestedAt = rig.Host.Time.GetUtcNow();

        var id = await rig.Admin.RequestDeletionAsync(caller, acme, Ct);
        (await rig.Admin.RequestDeletionAsync(caller, acme, Ct)).Should().Be(id, "a deletion already requested is the same operation");
        var operation = (await rig.Admin.GetOperationAsync(caller, acme, id, Ct))!;
        (operation.Kind, operation.State, operation.NotBefore, operation.Deadline).Should().Be(
            (OperationKind.TenantDeletion, OperationState.Pending, requestedAt + TimeSpan.FromDays(7), requestedAt + TimeSpan.FromDays(30)));
        (await rig.Tenants.GetAsync(acme, Ct))!.Status.Should().Be(TenantStatus.Deleting);
        var refused = async () => await rig.Host.Runner.StartAsync(Request(acme), Ct);
        await refused.Should().ThrowAsync<RunRefusedException>();

        rig.Host.Time.Advance(TimeSpan.FromDays(6));
        await rig.Admin.WithdrawDeletionAsync(caller, acme, Ct);
        (await rig.Admin.GetOperationAsync(caller, acme, id, Ct))!.State.Should().Be(OperationState.Withdrawn);
        (await rig.Tenants.GetAsync(acme, Ct))!.Status.Should().Be(TenantStatus.Suspended, "a withdrawal gives the tenant back the status it had");
        var withdrawn = (await rig.AuditOfAsync(acme)).Where(r => r.Action == AuditActions.TenantDelete).Select(r => r.Details["phase"]);
        withdrawn.Should().Equal("requested", "withdrawn");
        var again = async () => await rig.Admin.WithdrawDeletionAsync(caller, acme, Ct);
        (await again.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantDeleting);
    }

    [Fact]
    public async Task Past_its_grace_period_a_deletion_cannot_be_withdrawn_and_the_next_pass_deletes_the_tenant()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => o.Tenancy.DeletionGrace = TimeSpan.FromDays(1)));
        var acme = await rig.TenantAsync("acme");
        var globex = await rig.TenantAsync("globex");
        var caller = LifecycleRig.Caller(acme);
        await rig.RunAsync(acme, "acme's order 42");
        await rig.RunAsync(globex, "globex's order 7");
        var id = await rig.Admin.RequestDeletionAsync(caller, acme, Ct);

        (await rig.Retention.RunOnceAsync(Ct)).DeletionsCompleted.Should().Be(0, "the grace period has not passed");
        (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Should().HaveCount(1);
        rig.Host.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        var late = async () => await rig.Admin.WithdrawDeletionAsync(caller, acme, Ct);
        (await late.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantDeleting);

        var pass = await rig.Retention.RunOnceAsync(Ct);

        pass.DeletionsCompleted.Should().Be(1);
        var operation = (await rig.Data.GetOperationAsync(acme, id, Ct))!;
        operation.State.Should().Be(OperationState.Completed);
        operation.Progress.Keys.Should().Contain(TenantDeletion.Parts);
        (await rig.Tenants.GetAsync(acme, Ct))!.Status.Should().Be(TenantStatus.Deleted);
        (await rig.Runs.ListAsync(acme, new RunQuery(), Ct)).Items.Should().BeEmpty();
        (await rig.Runs.ListAsync(globex, new RunQuery(), Ct)).Items.Should().HaveCount(1, "another tenant is untouched");
        var audit = await rig.AuditOfAsync(acme);
        audit.Where(r => r.Action == AuditActions.TenantDelete).Select(r => r.Details["phase"]).Should().Equal("requested", "completed");
        (await rig.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Intact.Should().BeTrue("the deleted tenant's audit chain stays and verifies");
    }

    [Fact]
    public async Task A_deletion_that_fails_is_reported_overdue_past_its_deadline_and_goes_on_from_the_part_it_did_not_do()
    {
        var eraser = new FlakyEraser { Fails = true };
        await using var rig = await LifecycleRig.CreateAsync(b => b
            .WithOptions(o => { o.Tenancy.DeletionGrace = TimeSpan.FromHours(1); o.Tenancy.DeletionDeadline = TimeSpan.FromHours(2); })
            .WithServices(s => s.AddSingleton<IUserDataEraser>(eraser).AddLogging().AddHealthChecks().AddPrismAgentsHealthChecks()));
        var acme = await rig.TenantAsync("acme");
        var id = await rig.Admin.RequestDeletionAsync(LifecycleRig.Caller(acme), acme, Ct);
        rig.Host.Time.Advance(TimeSpan.FromHours(3));

        var failed = await rig.Retention.RunOnceAsync(Ct);

        failed.DeletionsOverdue.Should().Be(1, "the deletion failed and is past its deadline");
        var health = rig.Host.Services.GetRequiredService<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService>();
        var ready = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);
        ready.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, "an overdue deletion makes readiness degraded, not unready (WP-8.4)");
        var operation = (await rig.Data.GetOperationAsync(acme, id, Ct))!;
        (operation.State, operation.IsOverdue(rig.Host.Time.GetUtcNow())).Should().Be((OperationState.Failed, true));
        operation.Progress.Keys.Should().Contain(["runs_cancelled", "run_host"]).And.NotContain("erasers");
        operation.Error.Should().Contain("InvalidOperationException").And.NotContain("store is down", "the error names no message of the part that failed");

        eraser.Fails = false;
        var resumed = await rig.Retention.RunOnceAsync(Ct);

        resumed.DeletionsCompleted.Should().Be(1);
        (await rig.Data.GetOperationAsync(acme, id, Ct))!.State.Should().Be(OperationState.Completed);
        eraser.TenantErasures.Should().Be(2, "the part that failed ran again, once more");
    }

    [Fact]
    public async Task Tenant_administration_needs_its_permissions_and_a_deleted_tenant_cannot_be_suspended()
    {
        await using var rig = await LifecycleRig.CreateAsync(authorizer: new Management.ClaimsAuthorizer());
        var acme = await rig.TenantAsync("acme");
        var caller = Management.Callers.Of("acme", Permissions.TenantsManage);

        var suspend = async () => await rig.Admin.SuspendAsync(Management.Callers.Of("acme"), acme, "x", Ct);
        await suspend.Should().ThrowAsync<PermissionDeniedException>();
        var missing = async () => await rig.Admin.SuspendAsync(Management.Callers.Of("nobody", Permissions.TenantsManage), new TenantId("nobody"), "x", Ct);
        (await missing.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantNotFound);
        await rig.Admin.RequestDeletionAsync(caller, acme, Ct);
        var whileDeleting = async () => await rig.Admin.SuspendAsync(caller, acme, "x", Ct);
        (await whileDeleting.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantDeleting);
        var resume = async () => await rig.Admin.ResumeAsync(caller, acme, Ct);
        (await resume.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantDeleting);
    }

    [Fact]
    public async Task Quotas_are_read_and_changed_with_the_settings_permissions_and_a_change_is_audited_by_kind()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var acme = await rig.TenantAsync("acme");
        var caller = LifecycleRig.Caller(acme);

        await rig.Admin.UpdateQuotasAsync(caller, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 3)], Ct);

        (await rig.Admin.ReadQuotasAsync(caller, acme, Ct)).Should().Equal(new QuotaLimit(QuotaKind.ConcurrentRuns, 3));
        var change = (await rig.AuditOfAsync(acme)).Single(r => r.Action == AuditActions.QuotaChange);
        change.Details["quotas"].Should().Be("ConcurrentRuns");
        var bad = async () => await rig.Admin.UpdateQuotasAsync(caller, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, -1)], Ct);
        await bad.Should().ThrowAsync<ArgumentException>();
    }

    private static RunRequest Request(TenantId tenant) =>
        new() { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is my order?")], Caller = LifecycleRig.Caller(tenant) };

    private sealed class FlakyEraser : IUserDataEraser
    {
        public bool Fails { get; set; }

        public int TenantErasures { get; private set; }

        public ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct)
        {
            TenantErasures++;
            return Fails ? throw new InvalidOperationException("The memory store is down.") : ValueTask.CompletedTask;
        }
    }
}
