using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Configuration;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-4.6: the approval policy (design 08, sections 4.1 and 4.5; HIL-1, HIL-10). A rule covers a call by tool, by risk class, by a
/// predicate on the arguments and by origin; the deployment's rules and the agent's combine so that the stricter always wins; a tenant can tighten
/// any rule and relax none that is locked; a predicate that throws asks for approval; and approval on expiry is refused unless the deployment
/// allows it.</summary>
public sealed partial class ApprovalPolicyTests
{
    private static readonly ToolDescriptor Refund = new() { Name = "refund_order", Description = "Refunds an order.", Risk = ToolRisk.StateChanging, ParameterSchema = JsonElement.Parse("""{"type":"object"}""") };

    private static ApprovalCall Call(object arguments, ToolDescriptor? tool = null, ToolCallOrigin origin = ToolCallOrigin.Model) =>
        new(Tenancy.TenantId.Default, RunId.New(TimeProvider.System), "support", 0, "c1", tool ?? Refund, JsonSerializer.SerializeToElement(arguments), origin, "user:ana");

    private static ApprovalEvaluation Evaluate(ApprovalCall call, IReadOnlyList<ApprovalRule>? deployment = null, IReadOnlyList<ApprovalRule>? author = null,
        IReadOnlyList<ApprovalOverride>? tenant = null, ApprovalsOptions? options = null) =>
        ApprovalPolicyEvaluator.Evaluate(call, deployment ?? [], author ?? [], tenant ?? [], options ?? new ApprovalsOptions());

    private static ApprovalNeed Needed(ApprovalEvaluation evaluation) => evaluation.Should().BeOfType<ApprovalEvaluation.Needed>().Which.Need;

    public static TheoryData<string> RuleKinds => ["tool", "risk", "predicate", "origin"];

    [Theory]
    [MemberData(nameof(RuleKinds))]
    [Trait("Category", "Unit")]
    public void Each_kind_of_rule_covers_its_calls_and_no_other(string kind)
    {
        var rule = kind switch
        {
            "tool" => new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"] },
            "risk" => new ApprovalRule { MinimumRisk = ToolRisk.StateChanging, Approvers = ["group:leads"] },
            "predicate" => new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"], When = c => c.Arguments.GetProperty("amount").GetInt32() > 100 },
            _ => new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"], Origins = [ToolCallOrigin.Sandbox] },
        };
        var (covered, uncovered) = kind switch
        {
            "tool" => (Call(new { amount = 1 }), Call(new { amount = 1 }, Refund with { Name = "find_order" })),
            "risk" => (Call(new { amount = 1 }), Call(new { amount = 1 }, Refund with { Name = "find_order", Risk = ToolRisk.ReadOnly })),
            "predicate" => (Call(new { amount = 500 }), Call(new { amount = 50 })),
            _ => (Call(new { amount = 1 }, origin: ToolCallOrigin.Sandbox), Call(new { amount = 1 })),
        };

        var need = Needed(Evaluate(covered, author: [rule]));
        (need.Rule, need.Approvers.Assignees.Single()).Should().Be(("agent:0", "group:leads"));
        Evaluate(uncovered, author: [rule]).Should().BeOfType<ApprovalEvaluation.NotNeeded>();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void The_stricter_of_two_rules_wins()
    {
        var deployment = new ApprovalRule { MinimumRisk = ToolRisk.StateChanging, Approvers = ["group:security"], Expiry = TimeSpan.FromHours(8), AllowEdit = true, Locked = true };
        var author = new ApprovalRule
        {
            Tools = ["refund_order"],
            Approvers = ["group:leads"],
            Expiry = TimeSpan.FromHours(2),
            RequiredApprovers = 2,
            OnExpiry = ApprovalExpiryAction.EndRun,
            SeparateFromRequester = true,
            AllowEdit = false,
        };

        var need = Needed(Evaluate(Call(new { amount = 1 }), [deployment], [author]));

        need.Rule.Should().Be("deployment:0", "the deployment's rules are tried first, and name the approvers");
        need.Approvers.Should().Be(new ApproverRules
        {
            Assignees = ["group:security"],
            RequiredApprovers = 2,
            ExpiresAfter = TimeSpan.FromHours(2),
            OnExpiry = ApprovalExpiryAction.EndRun,
            AllowEdit = false,
            SeparateFromRequester = true,
        });
        Needed(Evaluate(Call(new { amount = 1 }), author: [author, deployment with { Locked = false }])).Approvers.ExpiresAfter.Should().Be(TimeSpan.FromHours(2));
        ApprovalPolicyEvaluator.Tighten(new ApproverRules { Assignees = ["a"], OnExpiry = ApprovalExpiryAction.Approve }, new ApproverRules { Assignees = ["b"] })
            .OnExpiry.Should().Be(ApprovalExpiryAction.Reject, "approving on expiry is the loosest action");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void A_tenant_can_tighten_any_rule_and_cannot_relax_a_locked_one()
    {
        var call = Call(new { amount = 1 });
        var open = new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"] };
        var autonomous = new ApprovalOverride("tool:refund_order", ApprovalOverrideMode.Autonomous);
        var require = new ApprovalOverride("risk:StateChanging", ApprovalOverrideMode.RequireApproval) { Assignees = ["group:tenant-admins"], RequiredApprovers = 3, ExpiresAfter = TimeSpan.FromMinutes(30) };

        Evaluate(call, author: [open], tenant: [autonomous]).Should().BeOfType<ApprovalEvaluation.NotNeeded>("an author's rule that is not locked can be relaxed");
        Needed(Evaluate(call, author: [open with { Locked = true }], tenant: [autonomous])).Rule.Should().Be("agent:0", "a locked rule stands");
        Needed(Evaluate(call, author: [open], tenant: [autonomous], options: new ApprovalsOptions { LockAuthorRules = true })).Rule.Should().Be("agent:0");
        Needed(Evaluate(call, [open], tenant: [autonomous])).Rule.Should().Be("deployment:0", "the deployment's rules are always locked");

        var tightened = Needed(Evaluate(call, author: [open], tenant: [require]));
        (tightened.Approvers.Assignees.Single(), tightened.Approvers.RequiredApprovers, tightened.Approvers.ExpiresAfter).Should().Be(("group:tenant-admins", 3, TimeSpan.FromMinutes(30)));
        var locked = Needed(Evaluate(call, author: [open with { Locked = true, Expiry = TimeSpan.FromMinutes(10) }], tenant: [require]));
        (locked.Approvers.Assignees.Single(), locked.Approvers.RequiredApprovers, locked.Approvers.ExpiresAfter).Should().Be(("group:leads", 3, TimeSpan.FromMinutes(10)),
            "a locked rule keeps its approvers and its expiry, and is tightened");
        Needed(Evaluate(call, tenant: [require])).Rule.Should().Be("tenant:risk:StateChanging", "a tenant can require approval where the author did not");
        Evaluate(call, tenant: [require with { Assignees = [] }]).Should().BeOfType<ApprovalEvaluation.Refused>("a request nobody may decide is refused");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void A_predicate_that_throws_asks_for_approval()
    {
        var rule = new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"], When = c => c.Arguments.GetProperty("missing").GetInt32() > 0 };

        Needed(Evaluate(Call(new { amount = 1 }), author: [rule])).Rule.Should().Be("agent:0");
        ApprovalPolicyEvaluator.Matches(rule, Call(new { amount = 1 })).Should().BeTrue();
    }

    [Fact]
    public async Task Approve_on_expiry_is_refused_without_the_option()
    {
        var rule = new ApprovalRule { Tools = ["refund_order"], Approvers = ["group:leads"], OnExpiry = ApprovalExpiryAction.Approve };
        Needed(Evaluate(Call(new { amount = 1 }), author: [rule])).Approvers.OnExpiry.Should().Be(ApprovalExpiryAction.Reject);
        Needed(Evaluate(Call(new { amount = 1 }), author: [rule], options: new ApprovalsOptions { AllowApproveOnExpiry = true })).Approvers.OnExpiry.Should().Be(ApprovalExpiryAction.Approve);

        ApprovalsOptionsValidator.Collect(new ApprovalsOptions { Rules = [new DeploymentApprovalRule { Tools = ["refund_order"], Approvers = ["group:security"], OnExpiry = ApprovalExpiryAction.Approve }] },
            ApprovalsOptionsValidator.Section).Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Approvals:Rules:0:OnExpiry");
        ApprovalsOptionsValidator.Collect(new ApprovalsOptions { AllowApproveOnExpiry = true, Rules = [new DeploymentApprovalRule { Tools = ["x"], Approvers = ["group:security"], OnExpiry = ApprovalExpiryAction.Approve }] },
            ApprovalsOptionsValidator.Section).Should().BeEmpty();

        var start = async () => await RigAsync([ScriptedSteps.Answer("unused")], a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:leads").OnExpiry(ApprovalExpiryAction.Approve)));
        var refused = (await start.Should().ThrowAsync<Exception>()).Which;
        refused.ToString().Should().Contain("AllowApproveOnExpiry");
        await using var allowed = await RigAsync([ScriptedSteps.Answer("unused")], a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:leads").OnExpiry(ApprovalExpiryAction.Approve)),
            h => h.WithOptions(o => o.Approvals.AllowApproveOnExpiry = true));
    }

    [Fact]
    public async Task A_rule_of_the_deployment_makes_a_call_wait_with_its_terms_in_the_journal()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("close_account", new { id = "7" }, "c1"), ScriptedSteps.Answer("Closed.")], host: h => h.WithOptions(o =>
        {
            o.Approvals.DefaultExpiry = TimeSpan.FromHours(6);
            o.Approvals.Rules.Add(new DeploymentApprovalRule { MinimumRisk = ToolRisk.Destructive, Approvers = ["group:security"], RequiredApprovers = 1, Reason = "Destructive calls need security." });
        }));
        var cursor = await rig.StartAsync();
        var screenedAt = rig.Host.Time.GetUtcNow();

        var wait = (await rig.RunAsync(cursor)).Single().Should().BeOfType<StepOutcome.Wait>().Which;

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.VerdictReason).Should().Be((StoredVerdict.Approval, "Destructive calls need security."));
        call.Approval.Should().Be(new ApprovalTerms
        {
            Subject = "tool:close_account",
            Rule = "deployment:0",
            Approvers = new ApproverRules { Assignees = ["group:security"], ExpiresAfter = TimeSpan.FromHours(6) },
            ExpiresAt = screenedAt + TimeSpan.FromHours(6),
            Reason = "Destructive calls need security.",
        });
        wait.Requests.Single().Approval.Should().Be(call.Approval, "the request a host is given is the journal's terms");
        rig.Close.Calls.Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void The_builder_writes_every_member_of_a_rule_and_the_definition_checks_its_quorum()
    {
        Func<ApprovalCall, bool> large = c => c.Arguments.TryGetProperty("amount", out var amount) && amount.GetInt32() > 100;
        var definition = new Prism.Agents.Definition.AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper").AddTool(new FakeTool("refund_order"), ToolRisk.StateChanging)
            .RequireApproval(r => r.ForTool("refund_order").ForRisk(ToolRisk.Destructive).AssignTo("user:a", "user:b").ExpiresAfter(TimeSpan.FromHours(1)).When(large)
                .FromOrigin(ToolCallOrigin.Sandbox).RequireApprovers(2).OnExpiry(ApprovalExpiryAction.EndRun).EscalateTo("user:c").AllowEdit().SeparateFromRequester()
                .Locked().WithReason("Large refunds."))
            .Build();

        definition.Approvals.Rules.Single().Should().Be(new ApprovalRule
        {
            Tools = ["refund_order"],
            MinimumRisk = ToolRisk.Destructive,
            Approvers = ["user:a", "user:b"],
            Expiry = TimeSpan.FromHours(1),
            When = large,
            Origins = [ToolCallOrigin.Sandbox],
            RequiredApprovers = 2,
            OnExpiry = ApprovalExpiryAction.EndRun,
            EscalationAssignees = ["user:c"],
            AllowEdit = true,
            SeparateFromRequester = true,
            Locked = true,
            Reason = "Large refunds.",
        });
        var unreachable = () => new Prism.Agents.Definition.AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper").AddTool(new FakeTool("refund_order"), ToolRisk.StateChanging)
            .RequireApproval(r => r.ForTool("refund_order").AssignTo("user:a").RequireApprovers(3).EscalateTo(" ")).Build();
        unreachable.Should().Throw<AgentConfigurationException>().Which.Errors.Select(e => e.Message).Should().Contain(m => m.Contains("names only 1", StringComparison.Ordinal))
            .And.Contain(m => m.Contains("blank escalation", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void The_deployment_rules_and_the_approval_settings_are_validated()
    {
        var errors = ApprovalsOptionsValidator.Collect(new ApprovalsOptions
        {
            DefaultExpiry = TimeSpan.Zero,
            Rules = [new DeploymentApprovalRule(), new DeploymentApprovalRule { Tools = ["x"], Approvers = ["group:a"], RequiredApprovers = 0, Expiry = TimeSpan.FromSeconds(-1) }],
        }, ApprovalsOptionsValidator.Section).Select(e => e.Setting).ToList();

        errors.Should().BeEquivalentTo(
            "Prism:Agents:Approvals:DefaultExpiry", "Prism:Agents:Approvals:Rules:0", "Prism:Agents:Approvals:Rules:0:Approvers",
            "Prism:Agents:Approvals:Rules:1:RequiredApprovers", "Prism:Agents:Approvals:Rules:1:Expiry");
        ApprovalsOptionsValidator.Collect(null, "p").Should().ContainSingle();
        new DeploymentApprovalRule { Tools = ["x"], Approvers = ["group:a"] }.ToRule().Locked.Should().BeTrue();
    }
}
