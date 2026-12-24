using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.14, <c>AgentNodeTests</c> (design 08, section 7; PLT-1): a governed agent as a node of a business workflow written in Prism AI
/// Workflow. The workflow <c>claims</c> takes a claim through <c>intake</c>, the agent node <c>review</c> (the agent <c>support</c>) and
/// <c>settle</c>: it completes with the agent's output; the agent's failure is the node's failure, with the run's end reason; an approval inside
/// the agent parks both the run and the workflow, sits in the same queue as the workflow's own gates, attributed to the run and the node, and
/// its decision resumes both; cancelling the workflow cancels the run; and a workflow resumed on another process re-attaches to the run it
/// started. The run records the instance and the node as its parent reference.</summary>
[Trait("Category", "Component")]
public sealed class AgentNodeTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Lead = Callers.Of("lead");

    [Fact]
    public async Task A_workflow_with_an_agent_node_completes_with_the_agents_output()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("The claim is valid.")]);

        var instance = await StartClaimAsync(rig.Process, "C-7");
        var ended = await TerminalAsync(rig.Process, instance);

        ended.Status.Should().Be(InstanceStatus.Completed);
        var result = JsonSerializer.Deserialize<ClaimContext>(ended.ResultJson!, JsonOptions.Default)!;
        result.Should().Be(new ClaimContext("C-7", "The claim is valid.", Settled: true), "the node's output is the run's answer, and the workflow went on to settle");
        var record = await NodeRunAsync(rig.Process, instance);
        (record.Status, record.AgentName).Should().Be((RunStatus.Completed, "support"));
        record.User.Should().Be(new UserId("clerk"), "the run acts for the instance's initiator");
        record.Id.Should().Be(new AgentNodeLineage(instance, "review", 0).RunId, "the run's identifier is derived from the instance, the node and the activation");
        AgentNodeLineage.Parse(record.IdempotencyKey).Should().Be(new AgentNodeLineage(instance, "review", 0), "the run records the workflow as its parent reference");
        (await rig.Host.GetStateAsync(Runs.Tenant, record.Id, Runs.Ct))!.Status.Should().Be(RunStatus.Completed, "the run is a run of its own on the host");
    }

    [Fact]
    public async Task The_agents_failure_is_the_nodes_failure_with_the_end_reason()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Never read.")],
            a => a.WithLimits(l => l with { MaxSteps = 1 }));

        var instance = await StartClaimAsync(rig.Process, "C-8");
        var ended = await TerminalAsync(rig.Process, instance);

        ended.Status.Should().Be(InstanceStatus.DeadStopped, "a run that did not complete stops its workflow");
        ended.TerminalReason.Should().Contain(nameof(RunEndReason.StepLimit)).And.Contain(AgentErrorCodes.RunStepLimit);
        var record = await NodeRunAsync(rig.Process, instance);
        record.Status.Should().Be(RunStatus.Failed);
        record.EndReason.Should().Be(RunEndReason.StepLimit);
    }

    [Fact]
    public async Task An_approval_inside_the_agent_parks_both_sits_in_the_workflows_queue_and_its_decision_resumes_both()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded the claim.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), gatedSettle: true);

        var instance = await StartClaimAsync(rig.Process, "C-9");
        var run = (await Runs.UntilAsync(() => FindNodeRunAsync(rig.Process, instance), r => r is not null))!.Id;
        var request = (await rig.ParkedAsync(run)).Pending.Single();
        var parked = await InstanceUntilAsync(rig.Process, instance, i => i.Status == InstanceStatus.AwaitingInput);
        parked.LeaseOwner.Should().BeNull("the workflow waits for its node's run without holding a lease");

        var queue = await PendingAsync(rig.Process);
        var agents = queue.Should().ContainSingle(a => a.IdempotencyKey == request.RequestId).Which;
        PrismWorkflowRunHost.ViewOf(agents).Should().Match<ApprovalRequestView>(v => v.Run == run.Value && v.WorkflowInstance == instance && v.WorkflowNode == "review",
            "the agent's approval is attributed to its run and to the node that started it");

        await rig.Control.DecideAsync(Lead, run, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);

        await InstanceUntilAsync(rig.Process, instance, i => i.Status == InstanceStatus.AwaitingApproval);
        var gate = (await PendingAsync(rig.Process)).Should().ContainSingle(a => a.InstanceId == instance && a.ExecutorId == "settle",
            "the workflow's own gate is in the same queue").Which;
        var decided = await rig.Process.Services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(gate.ApprovalId,
            new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve, DeciderIdOverride = "supervisor" }, null, Runs.Tenant.Value, Runs.Ct);
        decided.Kind.Should().Be(DecisionResultKind.Accepted);

        var ended = await TerminalAsync(rig.Process, instance);
        ended.Status.Should().Be(InstanceStatus.Completed);
        JsonSerializer.Deserialize<ClaimContext>(ended.ResultJson!, JsonOptions.Default)!.Review.Should().Be("Refunded the claim.");
        rig.Refund.Calls.Should().ContainSingle("the approved call ran once");
    }

    [Fact]
    public async Task Cancelling_the_workflow_cancels_the_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Never read.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        var instance = await StartClaimAsync(rig.Process, "C-10");
        var run = (await Runs.UntilAsync(() => FindNodeRunAsync(rig.Process, instance), r => r is not null))!.Id;
        await rig.ParkedAsync(run);

        var cancelled = await rig.Process.Services.GetRequiredService<IInstanceControl>().CancelAsync(instance, "The claim was withdrawn.", null, Runs.Tenant.Value, Runs.Ct);

        cancelled.Kind.Should().Be(ControlResultKind.Accepted);
        (await Runs.EndedAsync(rig.Host, run)).Status.Should().Be(RunStatus.Cancelled, "the run that the workflow started goes no further");
        (await Runs.UntilAsync(() => FindNodeRunAsync(rig.Process, instance), r => r!.IsTerminal))!.EndReason.Should().Be(RunEndReason.Cancelled);
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_workflow_resumed_on_another_process_re_attaches_to_the_run_it_started()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded on the second process.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        var instance = await StartClaimAsync(rig.Process, "C-11");
        var run = (await Runs.UntilAsync(() => FindNodeRunAsync(rig.Process, instance), r => r is not null))!.Id;
        var request = (await rig.ParkedAsync(run)).Pending.Single();
        await InstanceUntilAsync(rig.Process, instance, i => i.Status == InstanceStatus.AwaitingInput);

        rig.Process.Kill();
        var second = await rig.StartProcessAsync("b");
        await second.Services.GetRequiredService<IRunControl>().DecideAsync(Lead, run, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);

        var ended = await TerminalAsync(second, instance);
        ended.Status.Should().Be(InstanceStatus.Completed);
        JsonSerializer.Deserialize<ClaimContext>(ended.ResultJson!, JsonOptions.Default)!.Review.Should().Be("Refunded on the second process.");
        (await second.Services.GetRequiredService<IRunStore>().ListAsync(Runs.Tenant, new RunQuery(), Runs.Ct)).Items.Should().ContainSingle("the workflow started one run, and found it again");
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public void The_lineage_round_trips_through_the_runs_idempotency_key_and_names_a_valid_run()
    {
        var lineage = new AgentNodeLineage("0c4f6a/inst", "review", 3);

        AgentNodeLineage.Parse(lineage.Key).Should().Be(lineage);
        lineage.Key.Should().Be("workflow:0c4f6a/inst/review/3");
        lineage.RunId.Value.Should().StartWith("wf-").And.HaveLength(35);
        new AgentNodeLineage("0c4f6a/inst", "review", 3).RunId.Should().Be(lineage.RunId, "the same activation names the same run on every process");
        new AgentNodeLineage("0c4f6a/inst", "review", 4).RunId.Should().NotBe(lineage.RunId);
        AgentNodeLineage.Parse("order-42").Should().BeNull("a key that no node made names no workflow");
        AgentNodeLineage.Parse("workflow:inst/review/x").Should().BeNull();
        AgentNodeLineage.Parse(null).Should().BeNull();
        FluentActions.Invoking(() => AgentNodeLineage.CheckName("a/b")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => AgentNodeLineage.CheckName("review-1.a_b")).Should().NotThrow();
    }

    private static Task<AgentRig> RigAsync(ScriptedResponse[] script, Action<Definition.AgentBuilder>? agent = null, bool gatedSettle = false) =>
        AgentRig.StartAsync(script, agent, o => o.Services += s => s.AddSingleton<IWorkflowDefinition>(new ClaimsWorkflow(gatedSettle)));

    private static async Task<string> StartClaimAsync(WorkflowHostProcess process, string claim)
    {
        var started = await process.Services.GetRequiredService<IInstanceLauncher>().StartAsync(ClaimsWorkflow.WorkflowName, "1", new StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new ClaimContext(claim), JsonOptions.Default),
            InitiatorId = "clerk",
            ClaimImmediately = true,
        }, Runs.Tenant.Value, "claim-" + claim, Runs.Ct);
        started.Kind.Should().Be(StartResultKind.Accepted);
        return started.Instance!.InstanceId;
    }

    private static Task<WorkflowInstance> TerminalAsync(WorkflowHostProcess process, string instance) => InstanceUntilAsync(process, instance, i => i.Status.IsTerminal());

    private static async Task<WorkflowInstance> InstanceUntilAsync(WorkflowHostProcess process, string instance, Func<WorkflowInstance, bool> until) =>
        (await Runs.UntilAsync(async () =>
        {
            using var scope = TenantScope.Begin(Runs.Tenant.Value);
            return await process.Services.GetRequiredService<IInstanceStore>().GetAsync(instance, Runs.Ct);
        }, i => i is not null && until(i)))!;

    private static async Task<RunRecord?> FindNodeRunAsync(WorkflowHostProcess process, string instance) =>
        await process.Services.GetRequiredService<IRunStore>().FindByIdempotencyKeyAsync(Runs.Tenant, new AgentNodeLineage(instance, "review", 0).Key, Runs.Ct);

    private static async Task<RunRecord> NodeRunAsync(WorkflowHostProcess process, string instance) =>
        (await FindNodeRunAsync(process, instance)) ?? throw new InvalidOperationException("The node started no run.");

    private static async Task<IReadOnlyList<ApprovalRequest>> PendingAsync(WorkflowHostProcess process)
    {
        using var scope = TenantScope.Begin(Runs.Tenant.Value);
        return await process.Services.GetRequiredService<IApprovalStore>().QueryPendingAsync(Runs.Tenant.Value, null, 100, Runs.Ct);
    }
}

/// <summary>A claim, as the business workflow <c>claims</c> carries it.</summary>
public sealed record ClaimContext(string ClaimId, string? Review = null, bool Settled = false);

/// <summary>The business workflow of <see cref="AgentNodeTests"/>: <c>intake</c>, the agent node <c>review</c>, and <c>settle</c>, which may sit
/// behind an approval gate of the workflow's own.</summary>
internal sealed class ClaimsWorkflow(bool gatedSettle) : IWorkflowDefinition<ClaimContext, ClaimContext>
{
    public const string WorkflowName = "claims";

    public string Name => WorkflowName;

    public string Version => "1";

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var intake = context.UngatedNode(new ClaimIntake());
        var review = context.AgentNode("review", agent: "support",
            input: (ClaimContext c) => $"Review claim {c.ClaimId}.",
            output: (ClaimContext c, RunResult r) => c with { Review = r.Output });
        var settle = gatedSettle ? context.Node(new ClaimSettle(), gate => gate.Mode(ExecutionMode.RequireApproval)) : context.UngatedNode(new ClaimSettle());
        return ValueTask.FromResult(new WorkflowBuilder(intake)
            .AddAgentNode(review)
            .AddEdge(intake, review.Entry)
            .AddEdge(review.Exit, settle)
            .WithOutputFrom(settle)
            .Build());
    }
}

internal sealed class ClaimIntake() : HostExecutor<ClaimContext, ClaimContext>("intake")
{
    protected override ValueTask<ClaimContext> ExecuteCoreAsync(ClaimContext input, IWorkflowContext context, CancellationToken cancellationToken) => ValueTask.FromResult(input);
}

internal sealed class ClaimSettle() : HostExecutor<ClaimContext, ClaimContext>("settle")
{
    protected override ValueTask<ClaimContext> ExecuteCoreAsync(ClaimContext input, IWorkflowContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(input with { Settled = true });
}
