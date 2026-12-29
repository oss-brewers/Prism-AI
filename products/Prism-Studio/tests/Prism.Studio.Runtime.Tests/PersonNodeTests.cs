using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using static Prism.Studio.Runtime.Tests.CompositeFlows;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>Flows that wait for a person (T7.4).</summary>
internal static class PersonFlows
{
    public static FlowPlan Approval(object config) => Plan("support--approve",
        [
            Node("ok", "approval", config),
            Node("yes", "message", new { text = "approved by {{ok.decidedBy}}{{ok.modified}}" }),
            Node("no", "message", new { text = "rejected: {{ok.comment}}" }),
            Node("late", "message", new { text = "expired" }),
        ],
        [Edge("begin", "ok"), Edge("ok", "yes", "approved"), Edge("ok", "no", "rejected"), Edge("ok", "late", "expired")]);

    public static object Config(string[]? assignees = null, int required = 1, string? expiresAfter = null, string onExpiry = "reject", string onRejection = "branch",
        bool allowModification = false) =>
        new { title = "Refund {{sys.query}}?", details = "Amount 12", assignees = assignees ?? ["user:dana"], required, expiresAfter, onExpiry, onRejection, allowModification };

    public static FlowPlan Ask => Plan("support--ask",
        [
            Node("ask", "await-response", new
            {
                prompt = "Which order?",
                schema = new { type = "object", required = new[] { "order" }, properties = new { order = new { type = "string" } } },
            }),
            Node("say", "message", new { text = "order {{ask.answer.order}}" }),
        ],
        [Edge("begin", "ask"), Edge("ask", "say")]);
}

/// <summary>T7.4, runtime: the approval node is a gate of Prism AI Workflow: one approver, two of three, a rejection by its onRejection, an expiry by
/// each onExpiry, a modification only where allowed, and no decision by one who is not an assignee.</summary>
[Trait("Category", "Runtime")]
public sealed class ApprovalNodeTests
{
    private static ClaimsPrincipal Person(string subject, params string[] groups) =>
        new(new ClaimsIdentity([new Claim("sub", subject), .. groups.Select(g => new Claim("groups", g))], "test", "sub", "groups"));

    private static async Task<(FlowRig Rig, string Instance)> StartAsync(object config, string key)
    {
        var rig = await FlowRig.StartAsync([Flows.Artefact(PersonFlows.Approval(config))]);
        var instance = await rig.StartAsync("support--approve", "order 7", key);
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingApproval);
        return (rig, instance);
    }

    private static async Task<ApprovalRequest> PendingAsync(FlowRig rig, string instance)
    {
        using var scope = TenantScope.Begin(Plans.Acme.Value);
        return (await rig.Approvals.ListForInstanceAsync(instance, FlowRig.Ct)).Single(a => a.State == ApprovalState.Pending);
    }

    private static async Task<DecisionResult> DecideAsync(FlowRig rig, string approval, ClaimsPrincipal by, ApprovalOutcomeKind decision, string? comment = null,
        object? modified = null)
    {
        using var scope = TenantScope.Begin(Plans.Acme.Value);
        return await rig.Services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval, new ApprovalDecisionInput
        {
            Decision = decision,
            Comment = comment,
            ModifiedInput = modified is null ? null : JsonSerializer.SerializeToElement(modified),
        }, by, Plans.Acme.Value, FlowRig.Ct);
    }

    private static async Task<string> TextAsync(FlowRig rig, string instance)
    {
        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        return FlowRig.Result(ended).GetProperty("text").GetString()!;
    }

    [Fact]
    public async Task One_approver_approves_and_the_node_takes_its_approved_port()
    {
        var (rig, instance) = await StartAsync(PersonFlows.Config(), "run_approve_1");
        await using var _ = rig;
        var approval = await PendingAsync(rig, instance);
        approval.ExecutorId.Should().Be(ApprovalNodeCompiler.DecisionId("ok"));
        approval.Assignees.Should().Equal("user:dana");
        JsonElement.Parse(approval.ProposedInputJson!).EnumerateObject().Single(p => p.NameEquals("title") || p.NameEquals("Title")).Value.GetString()
            .Should().Be("Refund order 7?", "the approvers see the rendered question");

        (await DecideAsync(rig, approval.ApprovalId, Person("user:dana"), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.Accepted);

        (await TextAsync(rig, instance)).Should().Be("approved by user:dana");
    }

    [Fact]
    public async Task Two_of_three_approvers_are_needed()
    {
        var (rig, instance) = await StartAsync(PersonFlows.Config(["user:ann", "user:bob", "group:finance"], required: 2), "run_approve_2");
        await using var _ = rig;
        var approval = await PendingAsync(rig, instance);

        (await DecideAsync(rig, approval.ApprovalId, Person("user:ann"), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.QuorumPending);
        (await rig.UntilAsync(instance, _ => true)).Status.Should().Be(InstanceStatus.AwaitingApproval, "one approval of two does not move the instance");
        (await DecideAsync(rig, approval.ApprovalId, Person("cy", "finance"), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.Accepted);

        (await TextAsync(rig, instance)).Should().StartWith("approved by");
    }

    [Fact]
    public async Task A_rejection_takes_the_rejected_port_or_ends_the_run_as_set()
    {
        var (branch, branching) = await StartAsync(PersonFlows.Config(), "run_reject_1");
        await using (branch)
        {
            await DecideAsync(branch, (await PendingAsync(branch, branching)).ApprovalId, Person("user:dana"), ApprovalOutcomeKind.Reject, "No budget.");
            (await TextAsync(branch, branching)).Should().Be("rejected: No budget.");
        }

        var (end, ending) = await StartAsync(PersonFlows.Config(onRejection: "end"), "run_reject_2");
        await using (end)
        {
            await DecideAsync(end, (await PendingAsync(end, ending)).ApprovalId, Person("user:dana"), ApprovalOutcomeKind.Reject, "No budget.");
            (await end.EndedAsync(ending)).Status.Should().Be(InstanceStatus.DeadStopped);
        }
    }

    [Theory]
    [InlineData("reject", "expired")]
    [InlineData("approve", "approved by")]
    [InlineData("fail", null)]
    public async Task An_expiry_does_what_on_expiry_says(string onExpiry, string? text)
    {
        var (rig, instance) = await StartAsync(PersonFlows.Config(expiresAfter: "00:00:01", onExpiry: onExpiry), "run_expiry_" + onExpiry);
        await using var _ = rig;

        var ended = await rig.EndedAsync(instance);

        if (text is null)
        {
            ended.Status.Should().Be(InstanceStatus.DeadStopped);
        }
        else
        {
            ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
            FlowRig.Result(ended).GetProperty("text").GetString().Should().StartWith(text);
        }
    }

    [Fact]
    public async Task A_modification_reaches_modified_only_where_the_node_allows_it()
    {
        var (allowed, allowing) = await StartAsync(PersonFlows.Config(allowModification: true), "run_modify_1");
        await using (allowed)
        {
            var approval = await PendingAsync(allowed, allowing);
            (await DecideAsync(allowed, approval.ApprovalId, Person("user:dana"), ApprovalOutcomeKind.ApproveWithModification, modified: new { title = "Refund order 7?", details = " (Amount 10)" }))
                .Kind.Should().Be(DecisionResultKind.Accepted);
            (await TextAsync(allowed, allowing)).Should().Be("approved by user:dana (Amount 10)");
        }

        var (refused, refusing) = await StartAsync(PersonFlows.Config(), "run_modify_2");
        await using (refused)
        {
            var approval = await PendingAsync(refused, refusing);
            (await DecideAsync(refused, approval.ApprovalId, Person("user:dana"), ApprovalOutcomeKind.ApproveWithModification, modified: new { title = "x", details = "y" }))
                .Kind.Should().NotBe(DecisionResultKind.Accepted);
        }
    }

    [Fact]
    public async Task One_who_is_not_an_assignee_cannot_decide()
    {
        var (rig, instance) = await StartAsync(PersonFlows.Config(), "run_approve_3");
        await using var _ = rig;

        (await DecideAsync(rig, (await PendingAsync(rig, instance)).ApprovalId, Person("eve"), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.Forbidden);
    }

    [Fact]
    public async Task An_approval_assigned_to_a_role_is_decided_by_a_member_whose_caller_carries_the_role()
    {
        // As the workspace's scope makes a member's principal: their role as the group role:<role>, which ComponentCallers gives Prism AI Workflow
        // as the identity's roles.
        static ClaimsPrincipal Member(string subject, Kernel.WorkspaceRole role) => Planes.InProcess.ComponentCallers.For(
            new Principal(Plans.Acme, subject, PrincipalKind.User) { Groups = [Kernel.WorkspaceRoles.ToGroup(role)] }, Planes.InProcess.ComponentPermissions.Workflow);

        var (rig, instance) = await StartAsync(PersonFlows.Config(["role:editor"]), "run_approve_role");
        await using var _ = rig;
        var approval = await PendingAsync(rig, instance);
        approval.Assignees.Should().Equal("group:role:builder");

        (await DecideAsync(rig, approval.ApprovalId, Member("user:sam", Kernel.WorkspaceRole.Viewer), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.Forbidden);
        (await DecideAsync(rig, approval.ApprovalId, Member("user:dana", Kernel.WorkspaceRole.Builder), ApprovalOutcomeKind.Approve)).Kind.Should().Be(DecisionResultKind.Accepted);
        (await TextAsync(rig, instance)).Should().Be("approved by user:dana");
    }
}

/// <summary>T7.4, runtime: await-response parks the instance with no process held while it waits; an answer that does not fit the form asks again.</summary>
[Trait("Category", "Runtime")]
public sealed class AwaitResponseTests
{
    private static async Task<ExternalRequestRecord> RequestAsync(FlowRig rig, string instance)
    {
        for (var i = 0; i < 200; i++)
        {
            using (TenantScope.Begin(Plans.Acme.Value))
            {
                if ((await rig.Requests.ListForInstanceAsync(instance, FlowRig.Ct)).LastOrDefault(r => r.State == ExternalRequestState.Pending) is { } pending)
                {
                    return pending;
                }
            }

            await Task.Delay(50, FlowRig.Ct);
        }

        throw new TimeoutException("No request is pending.");
    }

    private static async Task RespondAsync(FlowRig rig, string instance, string request, object answer)
    {
        using var scope = TenantScope.Begin(Plans.Acme.Value);
        var result = await rig.Services.GetRequiredService<IInstanceControl>().RespondAsync(instance, request, JsonSerializer.SerializeToElement(answer), null, Plans.Acme.Value, FlowRig.Ct);
        result.Kind.Should().Be(ControlResultKind.Accepted);
    }

    [Fact]
    public async Task The_instance_holds_no_process_while_it_waits_and_an_answer_that_does_not_fit_asks_again()
    {
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(PersonFlows.Ask)]);
        var instance = await rig.StartAsync("support--ask", "x", "run_ask_1");
        var parked = await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput);
        parked.LeaseOwner.Should().BeNull();
        var first = await RequestAsync(rig, instance);
        first.PortId.Should().Be(NodeRequestKinds.PortId(NodeRequestKinds.Input, "ask"));
        await rig.StopProcessAsync();

        await rig.StartProcessAsync("b");
        await RespondAsync(rig, instance, first.RequestId, new { colour = "blue" });
        var again = await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingInput && i.UpdatedAt > parked.UpdatedAt);
        again.Status.Should().Be(InstanceStatus.AwaitingInput, "the answer did not fit the form, and the node asks again");
        ExternalRequestRecord second;
        do
        {
            second = await RequestAsync(rig, instance);
        }
        while (second.RequestId == first.RequestId);

        JsonElement.Parse(second.RequestJson!).GetProperty("data").GetProperty("faults").GetArrayLength().Should().BeGreaterThan(0);
        await RespondAsync(rig, instance, second.RequestId, new { order = "A-7" });

        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("order A-7");
    }
}

/// <summary>T7.4: the approval node's gate and verdicts, as configured.</summary>
[Trait("Category", "Unit")]
public sealed class ApprovalNodeUnitTests
{
    [Fact]
    public void The_gate_is_made_from_the_nodes_configuration()
    {
        var gate = new ApprovalGateBuilder();
        ApprovalNodeCompiler.Configure(gate, "ok", JsonSerializer.SerializeToElement(new
        {
            assignees = new[] { "user:dana", "group:finance", "role:admin", "", "plain" },
            required = 2,
            expiresAfter = "01:00:00",
            onExpiry = "approve",
            onRejection = "end",
            allowModification = true,
        }));

        var built = gate.Build();
        built.Mode.Should().Be(ExecutionMode.RequireApproval);
        built.Assignees.Should().Equal("user:dana", "group:finance", "group:role:admin", "plain");
        (built.RequiredApprovers, built.Expiry, built.OnExpiry, built.OnRejection, built.AllowModification, built.Locked)
            .Should().Be((2, TimeSpan.FromHours(1), ExpiryAction.AutoApprove, RejectionAction.DeadStop, true, true));

        var defaults = new ApprovalGateBuilder();
        ApprovalNodeCompiler.Configure(defaults, "ok", JsonSerializer.SerializeToElement(new { }));
        var plain = defaults.Build();
        (plain.RequiredApprovers, plain.Expiry, plain.OnExpiry, plain.OnRejection, plain.AllowModification).Should()
            .Be((1, ApprovalNodeCompiler.DefaultExpiry, ExpiryAction.DeadStop, RejectionAction.ReturnToNode, false));
        var failing = new ApprovalGateBuilder();
        ApprovalNodeCompiler.Configure(failing, "ok", JsonSerializer.SerializeToElement(new { onExpiry = "fail" }));
        failing.Build().OnExpiry.Should().Be(ExpiryAction.DeadStop);
    }

    [Fact]
    public void A_verdict_names_the_decision_the_decider_and_what_changed()
    {
        var proposal = new ApprovalProposal("Refund?", "Amount 12");
        var proposed = JsonSerializer.Serialize(proposal, JsonSerializerOptions.Web);

        ApprovalDecisionExecutor.VerdictOf(null, proposal).Should().Be(new ApprovalVerdict("approved", null, null, null));
        ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome { ApprovalId = "a", State = ApprovalState.Rejected, DeciderId = "dana", Reason = "No." }, proposal)
            .Should().Be(new ApprovalVerdict("rejected", "dana", "No.", null));
        ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome { ApprovalId = "a", State = ApprovalState.Expired }, proposal).Decision.Should().Be("expired");
        ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome
        {
            ApprovalId = "a",
            State = ApprovalState.Approved,
            ProposedInputJson = proposed,
            ModifiedInputJson = """{"title":"Refund?","details":"Amount 10"}""",
        }, proposal with { Details = "Amount 10" }).Modified.Should().Be("Amount 10");
        ApprovalDecisionExecutor.VerdictOf(new ApprovalOutcome { ApprovalId = "a", State = ApprovalState.Approved, ModifiedInputJson = proposed }, proposal).Modified.Should().BeNull();
    }

    [Fact]
    public async Task On_a_bare_workflow_an_approval_node_is_approved_by_no_one()
    {
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IWorkflowNodeFactory, ApprovalNodeFactory>();
        services.AddSingleton<IContainerNodeCompiler, ApprovalNodeCompiler>();
        await using var provider = services.BuildServiceProvider();
        var plan = PersonFlows.Approval(PersonFlows.Config());
        var workflow = provider.GetRequiredService<FlowWiring>().Wire(plan, "1.0.0", Plans.Acme, provider, new RunActivationContext(new RunId("r"), Plans.Acme, EnvironmentVariables.Empty)).Workflow;

        var events = new List<Microsoft.Agents.AI.Workflows.WorkflowEvent>();
        await using var running = await Microsoft.Agents.AI.Workflows.InProcessExecution.Lockstep.RunStreamingAsync(workflow, new AgentRunInput { Query = "q" }.ToJson(),
            cancellationToken: FlowRig.Ct);
        await foreach (var e in running.WatchStreamAsync(FlowRig.Ct))
        {
            events.Add(e);
        }

        events.OfType<NodeCompletedEvent>().Select(e => $"{e.NodeId}:{e.Port}").Should().Equal("begin:default", "ok:approved", "yes:default");
    }
}
