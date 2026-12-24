using Prism.Agents.Approvals;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-4.11: who may decide a request (design 08, sections 4.3 and 4.7; HIL-7). An assignee by name, with or without <c>user:</c>, or a
/// holder of an assignee group; the escalation assignees once the request has escalated; the requester only where duties are not separated; and
/// an edit only where the rules allow one. Each refusal says why.</summary>
[Trait("Category", "Unit")]
public sealed class ApproverCheckTests
{
    private static readonly ApproverRules Rules = new() { Assignees = ["user:lead", "group:support-leads"], EscalationAssignees = ["user:director"] };

    [Fact]
    public void An_assignee_by_name_or_group_is_admitted_and_anyone_else_is_refused_with_the_assignees()
    {
        ApproverCheck.Refusal(Rules, escalated: false, "lead", groups: [], requester: null, edited: false).Should().BeNull("a name matches with or without user:");
        ApproverCheck.Refusal(Rules, escalated: false, "user:ana", groups: ["support-leads"], requester: null, edited: false).Should().BeNull("a holder of the group may decide");

        ApproverCheck.Refusal(Rules, escalated: false, "user:mallory", groups: ["marketing"], requester: null, edited: false).Should()
            .Be("'user:mallory' is not one of the approvers of this request (user:lead, group:support-leads).");
    }

    [Fact]
    public void The_escalation_assignees_may_decide_only_once_the_request_has_escalated()
    {
        ApproverCheck.Refusal(Rules, escalated: false, "user:director", groups: [], requester: null, edited: false).Should().NotBeNull();
        ApproverCheck.Refusal(Rules, escalated: true, "user:director", groups: [], requester: null, edited: false).Should().BeNull();
    }

    [Fact]
    public void The_requester_may_decide_unless_the_rules_separate_duties()
    {
        ApproverCheck.Refusal(Rules, escalated: false, "user:lead", groups: [], requester: "lead", edited: false).Should().BeNull("these rules do not separate duties");
        ApproverCheck.Refusal(Rules with { SeparateFromRequester = true }, escalated: false, "user:lead", groups: [], requester: "lead", edited: false).Should()
            .Be("'user:lead' is the user the run acts for, and this request separates the approver from the requester.");
        ApproverCheck.Refusal(Rules with { SeparateFromRequester = true }, escalated: false, "user:lead", groups: [], requester: null, edited: false).Should().BeNull();
    }

    [Fact]
    public void An_edit_is_refused_unless_the_rules_allow_one()
    {
        ApproverCheck.Refusal(Rules, escalated: false, "user:lead", groups: [], requester: null, edited: true).Should().Be("This request does not allow an approver to edit the arguments.");
        ApproverCheck.Refusal(Rules with { AllowEdit = true }, escalated: false, "user:lead", groups: [], requester: null, edited: true).Should().BeNull();
    }

    [Fact]
    public void A_check_without_rules_or_a_decider_is_refused()
    {
        FluentActions.Invoking(() => ApproverCheck.Refusal(null!, false, "user:lead", [], null, false)).Should().Throw<ArgumentNullException>().WithParameterName("rules");
        FluentActions.Invoking(() => ApproverCheck.Refusal(Rules, false, " ", [], null, false)).Should().Throw<ArgumentException>().WithParameterName("decider");
    }
}
