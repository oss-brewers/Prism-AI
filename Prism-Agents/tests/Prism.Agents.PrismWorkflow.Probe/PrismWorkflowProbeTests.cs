using System.Text.Json;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using static Prism.Agents.PrismWorkflow.Probe.ProbeRig;

namespace Prism.Agents.PrismWorkflow.Probe;

/// <summary>
/// WP-0.6: each question P1 to P16 of design 08, section 6, asked of Prism AI Workflow as an application embeds it. Every case runs the
/// graph of design 08 §3.3 (<see cref="ProbeRunGraph"/>) with the scripted stepper (<see cref="ProbeStepper"/>), on processes that share
/// one set of Prism AI Workflow's stores (<see cref="ProbeStores"/>). The approval cases run in both shapes: <see cref="ApprovalShape.Port"/>,
/// design 08 §4.2 as written, and <see cref="ApprovalShape.Node"/>, Prism AI Workflow's approval raised from inside a node, which the
/// revised design adopts. Each case records its statements in <c>results/&lt;version&gt;/summary.txt</c>; ProbeFindings.md interprets them.
/// </summary>
[Trait("Category", "Integration")]
public sealed partial class PrismWorkflowProbeTests
{
    private static readonly InstanceStatus[] Parked = [InstanceStatus.AwaitingApproval, InstanceStatus.AwaitingInput, InstanceStatus.Suspended];

    // ------------------------------------------------------------------------------------------------------------------------------- P1

    [Fact]
    public async Task P1_a_turn_loop_checkpoints_each_step_and_a_second_process_resumes_from_the_latest()
    {
        var s = new ProbeStatements("P1");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p1" });
        rig.Stepper.LastStep = 5;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool block = true;
        rig.Stepper.Hook(3, async (_, ct) =>
        {
            if (!block)
            {
                return;
            }

            reached.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        });

        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p1");
        (await WithinAsync(reached.Task, TimeSpan.FromSeconds(10))).Should().BeTrue("the run reaches step 3 on process A");
        int checkpointsBefore = await rig.Stores.CheckpointCountAsync(id);
        string? latestBefore = (await rig.Stores.InstanceAsync(id)).LatestCheckpointId;

        a.Kill();
        bool stepCancelled = await WithinAsync(cancelled.Task, TimeSpan.FromSeconds(5));
        block = false;
        ProbeReplica b = await rig.StartReplicaAsync("B");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);

        StepAdvance? firstOnB = rig.Stepper.Advances.FirstOrDefault(x => x.Host == "B");
        IReadOnlyList<EventEnvelope> started = await rig.EventsAsync(id, WorkflowEventTypes.WorkflowStarted);
        s.Add("one checkpoint is committed per superstep of the turn loop: 3 when step 3 begins (start, step 1, step 2)", checkpointsBefore == 3)
         .Add("the instance points at the latest of them as step 3 runs", latestBefore is not null)
         .Add("stopping process A abruptly cancels the step it was in", stepCancelled, relied: null)
         .Add("process B claims the run and completes it", completed)
         .Add("process B resumes at step 3: its first advance is of step 3", firstOnB?.Step == 3)
         .Add("steps 1 and 2 were advanced once each in total, and the model was called once for each", rig.Stepper.AdvancesOf(1) == 1 && rig.Stepper.AdvancesOf(2) == 1
             && rig.Stepper.ModelCalls(1) == 1 && rig.Stepper.ModelCalls(2) == 1)
         .Add("every step 1 to 5 was committed once; step 3 by process B", rig.Stepper.CommittedCount() == 5 && rig.Stepper.CommittedBy(3) == "B")
         .Add("the claim on process B stores workflow.started with resumed: true", started.Count == 2 && Payload(started[1]).GetProperty("resumed").GetBoolean());
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P2

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P2_a_host_executor_raises_an_approval_under_a_subject_of_its_own_and_it_reaches_the_queue(ApprovalShape shape)
    {
        string tag = shape.ToString().ToLowerInvariant();
        var s = new ProbeStatements("P2", tag);
        ApprovalGate rule = Rule("alice", "bob", "carol") with { RequiredApprovers = 2, Expiry = TimeSpan.FromHours(2), RequireSegregationOfDuties = true };
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p2-" + tag, Shape = shape, Tools = new Dictionary<string, ApprovalGate> { ["refund"] = rule } });
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");

        string id = await rig.StartRunAsync(a, "run-p2-" + tag, initiator: "carol");
        bool parked = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        IReadOnlyList<ApprovalRequest> queue = await rig.Stores.Approvals.QueryPendingAsync(ProbeStores.Tenant, null, 50, default);
        IReadOnlyList<ApprovalRequest> alices = await rig.Stores.Approvals.QueryPendingAsync(ProbeStores.Tenant, ["alice"], 50, default);
        ApprovalRequest approval = queue.Single();
        DecisionResult byOutsider = await DecideAsync(a, approval.ApprovalId, ApprovalOutcomeKind.Approve, decider: "mallory");
        DecisionResult byInitiator = await DecideAsync(a, approval.ApprovalId, ApprovalOutcomeKind.Approve, decider: "carol");
        DecisionResult byOtherTenant = await DecideAsync(a, approval.ApprovalId, ApprovalOutcomeKind.Approve, tenant: "tenant-b");
        IReadOnlyList<AuditEntry> audit = await rig.Stores.Audit.QueryAsync(id, 100, default);
        EventEnvelope requested = (await rig.EventsAsync(id, WorkflowEventTypes.ApprovalRequested)).Single();
        string? proposed = Payload(requested).GetProperty("proposedInput").GetString();

        s.Add("the run parks as AwaitingApproval", parked)
         .Add("IApprovalStore.QueryPendingAsync returns the approval, under the subject tool:refund, not the raising node's id", queue.Count == 1 && approval.ExecutorId == "tool:refund")
         .Add("the approval carries the assignees, the quorum and the expiry of the gate it was raised with",
             approval.Assignees.SequenceEqual(["alice", "bob", "carol"]) && approval.RequiredApprovers == 2 && approval.ExpiresAt - approval.CreatedAt == TimeSpan.FromHours(2))
         .Add("the queue filtered by assignee lists it for alice", alices.Count == 1)
         .Add("a decision by someone who is not an assignee is Forbidden", byOutsider.Kind == DecisionResultKind.Forbidden)
         .Add("segregation of duties refuses the initiator of the instance (N1 closed: the initiator is recorded)",
             approval.InitiatorId == "carol" && byInitiator.Kind == DecisionResultKind.Forbidden)
         .Add("a decision for another tenant is answered NotFound (N3 closed)", byOtherTenant.Kind == DecisionResultKind.NotFound)
         .Add("the refused decisions are audited (N3 closed)", audit.Count(e => e.Action == "approval.refused") == 3)
         .Add("approval.requested carries the view as the node gave it, so what is in the view reaches the event history (the view by reference stays)",
             proposed is not null && proposed.Contains("run-p2-" + tag, StringComparison.Ordinal) && proposed.Contains(ProbeRunGraph.Sha256("""{"amount":900}"""), StringComparison.Ordinal))
         .Add("the view by reference keeps the arguments out of the approval and its event", !proposed!.Contains("900", StringComparison.Ordinal) && approval.ProposedInputJson == proposed);

        DecisionResult first = await DecideAsync(a, approval.ApprovalId, ApprovalOutcomeKind.Approve, decider: "alice");
        DecisionResult second = await DecideAsync(a, approval.ApprovalId, ApprovalOutcomeKind.Approve, decider: "bob");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        s.Add("the quorum of two approves at the second vote, and the run completes with the tool executed once",
            first.Kind == DecisionResultKind.QuorumPending && second.Kind == DecisionResultKind.Accepted && completed && rig.Stepper.Executions.Count(e => e.Executed) == 1);
        await s.VerifyAsync();
    }

    [Fact]
    public async Task P2_the_view_of_an_approval_reaches_the_event_history_and_the_approval_routes_return_no_input()
    {
        var s = new ProbeStatements("P2", "view");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p2-view", ViewCarriesArguments = true, Tools = new Dictionary<string, ApprovalGate> { ["refund"] = Rule() } });
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1", arguments: """{"account":"GB00SECRET"}""")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p2-view");
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        EventEnvelope requested = (await rig.EventsAsync(id, WorkflowEventTypes.ApprovalRequested)).Single();
        bool live = rig.Stores.Published.Any(p => p.Event.EventType == WorkflowEventTypes.ApprovalRequested && p.Event.PayloadJson.Contains("GB00SECRET", StringComparison.Ordinal));

        // The approval routes answer with ApprovalDto (GET /approvals, GET /approvals/{id}): no member carries the proposed input.
        bool routesCarryInput = typeof(ApprovalDto).GetProperties().Any(p => p.Name.Contains("Input", StringComparison.Ordinal));

        s.Add("arguments put in the view are stored in approval.requested and delivered live (the view must hold none)",
            requested.PayloadJson.Contains("GB00SECRET", StringComparison.Ordinal) && live)
         .Add("the approval routes return no input, so an approver's screen reads the request from Prism-Agents (N18 unchanged)", !routesCarryInput);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P3

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P3_the_run_parks_as_AwaitingApproval_while_the_approval_is_pending(ApprovalShape shape)
    {
        string tag = shape.ToString().ToLowerInvariant();
        var s = new ProbeStatements("P3", tag);
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p3-" + tag, Shape = shape, Tools = new Dictionary<string, ApprovalGate> { ["refund"] = Rule() } });
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");

        string id = await rig.StartRunAsync(a, "run-p3-" + tag);
        bool parked = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(200);
        WorkflowInstance instance = await rig.Stores.InstanceAsync(id);
        IReadOnlyList<ExternalRequestRecord> requests = await rig.Stores.Requests.ListForInstanceAsync(id, default);
        IReadOnlyList<EventEnvelope> waiting = await rig.EventsAsync(id, WorkflowEventTypes.WorkflowWaiting);

        s.Add("the instance is AwaitingApproval, with no lease", parked && instance.Status == InstanceStatus.AwaitingApproval && instance.LeaseOwner is null)
         .Add("one workflow.waiting is stored, with the status AwaitingApproval and the reason approval",
             waiting.Count == 1 && Payload(waiting[0]).GetProperty("status").GetString() == "AwaitingApproval" && Payload(waiting[0]).GetProperty("reason").GetString() == "approval");
        if (shape == ApprovalShape.Port)
        {
            s.Add("the request on the port decisions is pending beside the approval", requests.Count == 1 && requests[0].PortId == "decisions" && requests[0].State == ExternalRequestState.Pending);
        }
        else
        {
            s.Add("no request port is on the path: the instance has no request", requests.Count == 0);
        }

        await s.VerifyAsync();
    }
}
