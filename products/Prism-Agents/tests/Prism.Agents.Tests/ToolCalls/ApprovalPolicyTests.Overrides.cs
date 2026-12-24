using Prism.Agents.Approvals;
using Prism.Agents.Configuration;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-4.6: how the rules that match a call combine, and how a tenant's override applies to them (design 08, section 4.5): a rule locked
/// anywhere keeps the whole match locked, an override that names the tool wins over one that names its risk class, an override relaxes the
/// approvers and expiry of an unlocked rule and keeps what it does not name, and the stricter action on expiry and the shorter expiry win.</summary>
public sealed partial class ApprovalPolicyTests
{
    private static readonly ApprovalRule Leads = new() { Tools = ["refund_order"], Approvers = ["group:leads"], Expiry = TimeSpan.FromHours(1) };

    [Fact]
    [Trait("Category", "Unit")]
    public void A_match_with_one_locked_rule_stays_locked_against_a_tenants_autonomy()
    {
        var call = Call(new { amount = 1 });
        var autonomous = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.Autonomous);

        var need = Needed(Evaluate(call, deployment: [Leads with { Approvers = ["group:security"] }], author: [Leads], tenant: [autonomous]));
        var authorLockedSecond = Needed(Evaluate(call, author: [Leads, Leads with { Approvers = ["group:security"], Locked = true }], tenant: [autonomous]));

        need.Rule.Should().Be("deployment:0", "the deployment's rule is locked, so the match is, though the agent's rule beside it is not");
        authorLockedSecond.Rule.Should().Be("agent:0", "a locked rule later in the match locks it too");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void An_override_that_names_the_tool_wins_over_one_that_names_its_risk_class()
    {
        var byRisk = new ApprovalOverride("risk:StateChanging", ApprovalOverrideMode.Autonomous);
        var byTool = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.RequireApproval) { Assignees = ["group:tenant-admins"] };

        var need = Needed(Evaluate(Call(new { amount = 1 }), tenant: [byRisk, byTool]));

        (need.Rule, need.Approvers.Assignees.Single()).Should().Be(("tenant:tool:refund_order", "group:tenant-admins"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void An_override_of_an_unlocked_rule_replaces_what_it_names_and_keeps_the_rest()
    {
        var call = Call(new { amount = 1 });
        var longer = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.RequireApproval) { Assignees = ["group:tenant-admins"], ExpiresAfter = TimeSpan.FromHours(4) };
        var silent = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.RequireApproval) { RequiredApprovers = 2 };
        var options = new ApprovalsOptions { DefaultExpiry = TimeSpan.FromHours(24) };

        var replaced = Needed(Evaluate(call, author: [Leads], tenant: [longer], options: options)).Approvers;
        var kept = Needed(Evaluate(call, author: [Leads], tenant: [silent], options: options)).Approvers;

        (replaced.Assignees.Single(), replaced.ExpiresAfter).Should().Be(("group:tenant-admins", TimeSpan.FromHours(4)), "a rule that is not locked can be relaxed");
        (kept.Assignees.Single(), kept.ExpiresAfter, kept.RequiredApprovers).Should().Be(("group:leads", TimeSpan.FromHours(1), 2),
            "what the override does not name stays the rule's, and the quorum is tightened");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void A_tenants_own_requirement_takes_its_expiry_or_the_deployments_default()
    {
        var call = Call(new { amount = 1 });
        var options = new ApprovalsOptions { DefaultExpiry = TimeSpan.FromHours(24) };
        var require = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.RequireApproval) { Assignees = ["group:tenant-admins"] };

        Needed(Evaluate(call, tenant: [require with { ExpiresAfter = TimeSpan.FromMinutes(45) }], options: options)).Approvers.ExpiresAfter.Should().Be(TimeSpan.FromMinutes(45));
        Needed(Evaluate(call, tenant: [require], options: options)).Approvers.ExpiresAfter.Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void A_request_that_nobody_may_decide_is_refused_with_the_reason()
    {
        var nobody = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.RequireApproval);

        var refused = Evaluate(Call(new { amount = 1 }), tenant: [nobody]).Should().BeOfType<ApprovalEvaluation.Refused>().Which;

        refused.Reason.Should().Be("The approval policy for 'refund_order' names no approver, so the call cannot be approved; it did not run.");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Tightening_keeps_the_shorter_expiry_and_the_stricter_action_on_expiry()
    {
        ApproverRules Rules(TimeSpan? expiry, ApprovalExpiryAction onExpiry) => new() { Assignees = ["group:leads"], ExpiresAfter = expiry, OnExpiry = onExpiry };
        var hour = TimeSpan.FromHours(1);
        var day = TimeSpan.FromDays(1);

        ApprovalPolicyEvaluator.Tighten(Rules(hour, ApprovalExpiryAction.EndRun), Rules(day, ApprovalExpiryAction.Approve)).Should()
            .Match<ApproverRules>(r => r.ExpiresAfter == hour && r.OnExpiry == ApprovalExpiryAction.EndRun);
        ApprovalPolicyEvaluator.Tighten(Rules(day, ApprovalExpiryAction.Approve), Rules(hour, ApprovalExpiryAction.Reject)).Should()
            .Match<ApproverRules>(r => r.ExpiresAfter == hour && r.OnExpiry == ApprovalExpiryAction.Reject);
        ApprovalPolicyEvaluator.Tighten(Rules(hour, ApprovalExpiryAction.Reject), Rules(null, ApprovalExpiryAction.Reject)).ExpiresAfter.Should().Be(hour, "no expiry is the longest");
        ApprovalPolicyEvaluator.Tighten(Rules(null, ApprovalExpiryAction.Reject), Rules(day, ApprovalExpiryAction.Reject)).ExpiresAfter.Should().Be(day);
        ApprovalPolicyEvaluator.Tighten(Rules(null, ApprovalExpiryAction.Reject), Rules(null, ApprovalExpiryAction.Reject)).ExpiresAfter.Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task The_policy_refuses_missing_arguments()
    {
        var call = Call(new { amount = 1 });
        var options = new ApprovalsOptions();
        var rules = new ApproverRules { Assignees = ["group:leads"] };

        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Evaluate(null!, [], [], [], options)).Should().Throw<ArgumentNullException>().WithParameterName("call");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Evaluate(call, null!, [], [], options)).Should().Throw<ArgumentNullException>().WithParameterName("deployment");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Evaluate(call, [], null!, [], options)).Should().Throw<ArgumentNullException>().WithParameterName("author");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Evaluate(call, [], [], null!, options)).Should().Throw<ArgumentNullException>().WithParameterName("tenant");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Evaluate(call, [], [], [], null!)).Should().Throw<ArgumentNullException>().WithParameterName("options");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Matches(null!, call)).Should().Throw<ArgumentNullException>().WithParameterName("rule");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Matches(Leads, null!)).Should().Throw<ArgumentNullException>().WithParameterName("call");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Tighten(null!, rules)).Should().Throw<ArgumentNullException>().WithParameterName("first");
        FluentActions.Invoking(() => ApprovalPolicyEvaluator.Tighten(rules, null!)).Should().Throw<ArgumentNullException>().WithParameterName("other");
        await FluentActions.Awaiting(async () => await ApprovalPolicyEvaluator.Instance.ScreenAsync(null!, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>()
            .WithParameterName("call");
    }
}
