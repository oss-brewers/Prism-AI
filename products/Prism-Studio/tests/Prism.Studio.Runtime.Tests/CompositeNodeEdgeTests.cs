using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using static Prism.Studio.Runtime.Tests.CompositeFlows;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.3 and T7.4, runtime: an approval without a title asks with an empty one and leaves out an assignee that is not a name; an agent node
/// that names no agent does not build, and the run stops.</summary>
[Trait("Category", "Runtime")]
public sealed class CompositeNodeEdgeTests
{
    [Fact]
    public async Task An_approval_without_a_title_asks_with_an_empty_one_and_an_assignee_that_is_not_a_name_is_left_out()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(PersonFlows.Approval(new { assignees = new object[] { "user:dana", 7, "" } }))]);
        var instance = await rig.StartAsync("support--approve", "order 7", "run_approve_edge_1");
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingApproval);
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            var approval = (await rig.Approvals.ListForInstanceAsync(instance, FlowRig.Ct)).Single();
            approval.Assignees.Should().Equal("user:dana");
            approval.ProposedInputJson.Should().Contain("\"\"", "the question is empty");
            var dana = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user:dana")], "test", "sub", "groups"));
            (await rig.Services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve },
                dana, Plans.Acme.Value, FlowRig.Ct)).Kind.Should().Be(DecisionResultKind.Accepted);
        }

        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("approved by user:dana");
    }

    [Fact]
    public async Task An_agent_node_that_names_no_agent_does_not_build_and_the_run_stops()
    {
        var flow = Plan("support--nameless", [Node("ask", "agent", new { prompt = "Review it" })], [Edge("begin", "ask")]);
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(flow)]);
        var instance = await rig.StartAsync("support--nameless", "q", "run_agent_edge_1");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().NotBe(InstanceStatus.Completed);
        ended.TerminalReason.Should().Contain("names no agent");
    }
}
