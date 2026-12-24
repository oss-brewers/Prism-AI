using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-4.9, <c>TenantApprovalPolicyTests</c> (design 08, section 4.5; HIL-10) with the in-process host, where a tenant's policy is read
/// from its settings: a tenant requires approval where the author did not; it cannot relax a locked rule, and may relax one that is not; each
/// tenant has its own; a policy that cannot be read makes a covered call wait and refuses any other, audited as <c>policy.unavailable</c>; a
/// change does not alter a request already pending; and the policy is written under <c>policy.write</c>, validated and audited.</summary>
[Trait("Category", "Component")]
public sealed class TenantApprovalPolicyTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Writer = Callers.With(Permissions.PolicyWrite, Permissions.SettingsWrite, Permissions.SettingsRead);

    private static async Task<Rig> RigAsync(ScriptedResponse[] script, Action<AgentBuilder>? agent = null, Action<AgentTestHost.Builder>? host = null)
    {
        var rig = await Steppers.RigAsync(script, agent, h =>
        {
            h.Authorizing();
            host?.Invoke(h);
        }, runHost: true);
        await rig.Host.Services.GetRequiredService<ITenantStore>().CreateAsync(TenantId.Default, new NewTenant { CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);
        return rig;
    }

    private static ValueTask<TenantSettingsVersion> WriteAsync(Rig rig, params TenantApprovalRule[] rules) =>
        rig.Host.Services.GetRequiredService<ITenantAdministration>().UpdateApprovalPolicyAsync(Writer, TenantId.Default, new TenantApprovalPolicy { Rules = rules }, Ct);

    private static async Task<RunHandle> StartAsync(Rig rig) => await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);

    [Fact]
    public async Task A_tenant_requires_approval_where_the_author_did_not()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        await WriteAsync(rig, new TenantApprovalRule { Subject = "tool:find_order", Assignees = ["user:lead"], ExpiresAfter = TimeSpan.FromHours(2) });

        var handle = await StartAsync(rig);

        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single();
        (request.Approval!.Rule, request.Approval.Subject).Should().Be(("tenant:tool:find_order", "tool:find_order"));
        request.Approval.Approvers.Assignees.Should().Equal("user:lead");
        request.Approval.ExpiresAt.Should().Be(rig.Host.Time.GetUtcNow() + TimeSpan.FromHours(2));
        rig.Find.Calls.Should().BeEmpty();
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_tenant_requires_approval_by_risk_class_as_well()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        await WriteAsync(rig, new TenantApprovalRule { Subject = "risk:read_only", Assignees = ["group:support-leads"] });

        var handle = await StartAsync(rig);

        (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single().Approval!.Rule.Should().Be("tenant:risk:read_only");
    }

    [Fact]
    public async Task A_tenant_cannot_relax_a_locked_rule_and_may_relax_one_that_is_not()
    {
        // Each host has a script of its own: a scripted response's contents are the host's once it is returned.
        static ScriptedResponse[] Script() => [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")];
        var autonomous = new TenantApprovalRule { Subject = "tool:refund_order", Mode = ApprovalOverrideMode.Autonomous };
        await using var locked = await RigAsync(Script(), a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").Locked()));
        await using var open = await RigAsync(Script(), a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        await WriteAsync(locked, autonomous);
        await WriteAsync(open, autonomous);

        var held = await StartAsync(locked);
        var free = await StartAsync(open);

        (await locked.StatusAsync(held, RunStatus.WaitingForApproval)).Pending.Should().ContainSingle("a locked rule is never relaxed");
        var result = await free.WaitAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        result.Status.Should().Be(RunStatus.Completed, $"a rule the author did not lock may be relaxed ({result.Error})");
        open.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task Two_tenants_running_one_agent_get_their_own_policies()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var tenants = rig.Host.Services.GetRequiredService<ITenantStore>();
        await tenants.CreateAsync(new TenantId("acme"), new NewTenant { CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);
        await rig.Host.Services.GetRequiredService<ITenantAdministration>().UpdateApprovalPolicyAsync(Callers.Of("acme", Permissions.PolicyWrite), new TenantId("acme"),
            new TenantApprovalPolicy { Rules = [new TenantApprovalRule { Subject = "tool:find_order", Assignees = ["user:acme-lead"] }] }, Ct);
        var overrides = rig.Host.Services.GetRequiredService<IApprovalPolicyOverrides>();

        (await overrides.GetAsync(new TenantId("acme"), "support", null, Ct)).Should().ContainSingle().Which.Assignees.Should().Equal("user:acme-lead");
        (await overrides.GetAsync(TenantId.Default, "support", null, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreadable_policy_makes_a_covered_call_wait_refuses_any_other_and_is_audited()
    {
        var broken = Substitute.For<IApprovalPolicyOverrides>();
        broken.GetAsync(default, default!, default, default).ReturnsForAnyArgs<ValueTask<IReadOnlyList<TenantApprovalRule>>>(_ => throw new TimeoutException("the store did not answer"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), h => h.WithServices(s => s.Replace(ServiceDescriptor.Singleton(broken))));

        var handle = await StartAsync(rig);

        (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single().CallId.Should().Be("c2", "a call the author's rule covers waits under it");
        var calls = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls;
        var refused = calls.Single(c => c.CallId == "c1");
        (refused.Verdict, refused.VerdictReason).Should().Match<(ToolVerdict, string?)>(v => v.Item1 == ToolVerdict.Deny && v.Item2!.StartsWith(AgentErrorCodes.PolicyUnavailable + ":"));
        (await rig.Host.AuditAsync()).Where(r => r.Action == AuditActions.PolicyUnavailable).Select(r => r.TargetId).Should().BeEquivalentTo(["find_order", "refund_order"]);
    }

    [Fact]
    public async Task A_change_does_not_alter_a_pending_request()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        var handle = await StartAsync(rig);
        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single();

        await WriteAsync(rig, new TenantApprovalRule { Subject = "tool:refund_order", Assignees = ["user:boss"] });

        (await rig.StateAsync(handle, _ => true)).Pending.Single().Approval!.Approvers.Assignees.Should().Equal("user:lead");
        var boss = async () => await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:boss"), Ct);
        (await boss.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task The_policy_is_written_under_policy_write_validated_and_audited()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var admin = rig.Host.Services.GetRequiredService<ITenantAdministration>();
        var policy = new TenantApprovalPolicy { Rules = [new TenantApprovalRule { Subject = "tool:refund_order", Assignees = ["user:lead"] }] };

        var unpermitted = async () => await admin.UpdateApprovalPolicyAsync(Callers.With(Permissions.SettingsWrite), TenantId.Default, policy, Ct);
        var throughSettings = async () => await admin.UpdateSettingsAsync(Callers.With(Permissions.SettingsWrite), TenantId.Default, new TenantSettings { Approvals = policy }, 0, Ct);
        var badSubject = async () => await WriteAsync(rig, new TenantApprovalRule { Subject = "refund_order" });
        var twice = async () => await WriteAsync(rig, policy.Rules[0], policy.Rules[0] with { Assignees = ["user:boss"] });
        var noQuorum = async () => await WriteAsync(rig, policy.Rules[0] with { RequiredApprovers = 0 });

        await unpermitted.Should().ThrowAsync<PermissionDeniedException>();
        await throughSettings.Should().ThrowAsync<PermissionDeniedException>("a write of the settings that changes the approval policy needs policy.write too");
        foreach (var invalid in new[] { badSubject, twice, noQuorum })
        {
            (await invalid.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalRuleInvalid);
        }

        var written = await WriteAsync(rig, policy.Rules.ToArray());
        written.Settings.Approvals.Should().Be(policy);
        (await admin.ReadSettingsAsync(Writer, TenantId.Default, null, Ct))!.Settings.Approvals.Should().Be(policy, "the policy is kept in the tenant's settings");
        var change = (await rig.Host.AuditAsync()).Single(r => r.Action == AuditActions.PolicyChange);
        (change.Details["subjects"], change.TargetKind).Should().Be(("tool:refund_order", "tenant"));
    }
}
