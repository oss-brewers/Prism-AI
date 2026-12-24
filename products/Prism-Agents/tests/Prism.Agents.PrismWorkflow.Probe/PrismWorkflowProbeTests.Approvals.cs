using System.Text.Json;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using static Prism.Agents.PrismWorkflow.Probe.ProbeRig;

namespace Prism.Agents.PrismWorkflow.Probe;

public sealed partial class PrismWorkflowProbeTests
{
    private static ProbeGraphOptions Graph(string name, ApprovalShape shape, ApprovalGate? rule = null) => new()
    {
        Name = $"agent.{name}-{shape.ToString().ToLowerInvariant()}",
        Shape = shape,
        Tools = new Dictionary<string, ApprovalGate> { ["refund"] = rule ?? Rule() }
    };

    private static string Tag(ApprovalShape shape) => shape.ToString().ToLowerInvariant();

    // ------------------------------------------------------------------------------------------------------------------------------- P4

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P4_after_the_decision_the_run_resumes_without_the_sweep(ApprovalShape shape)
    {
        var s = new ProbeStatements("P4", Tag(shape));
        await using ProbeRig rig = Create(Graph("p4", shape));
        rig.Stepper.LastStep = 2;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        ProbeReplica b = await rig.StartReplicaAsync("B");
        string id = await rig.StartRunAsync(a, "run-p4-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        ApprovalRequest approval = await rig.SingleApprovalAsync(id);

        await DecideAsync(b, approval.ApprovalId, ApprovalOutcomeKind.Approve);
        WorkflowInstance afterDecision = await rig.Stores.InstanceAsync(id);
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);

        var published = rig.Stores.Published.Where(p => p.Event.InstanceId == id).ToList();
        var waits = published.Where(p => p.Event.EventType == WorkflowEventTypes.WorkflowWaiting).ToList();
        var secondPark = waits.Where(p => Payload(p.Event).GetProperty("status").GetString() == "AwaitingInput").ToList();
        TestContext.Current.TestOutputHelper?.WriteLine("events: " + string.Join(", ", published.Select(p => $"{p.Process}:{p.Event.EventType}"
            + (p.Event.EventType == WorkflowEventTypes.WorkflowWaiting ? Payload(p.Event).GetProperty("status").GetString() : ""))));
        s.Add("the decision wakes the instance at once: it is no longer parked when the decision returns",
            afterDecision.Status is InstanceStatus.Dispatchable or InstanceStatus.Running or InstanceStatus.Completed)
         .Add("the run completes after the decision, with no sweep running", completed)
         .Add("the tool executed once, after the decision", rig.Stepper.Executions.Count(e => e.Executed) == 1);
        if (shape == ApprovalShape.Port)
        {
            int parkIndex = secondPark.Count == 1 ? published.IndexOf(secondPark[0]) : -1;
            string? claimer = parkIndex < 0 ? null : published.Take(parkIndex).LastOrDefault(p => p.Event.EventType == WorkflowEventTypes.WorkflowStarted).Process;
            var answers = DecisionBridge.Answers.Where(x => x.InstanceId == id).ToList();
            // Two orders occur. Mostly the claim after the decision parks the run again on the request as AwaitingInput (N12 as read), and the
            // bridge answers that park. Sometimes (about one run in ten here) the bridge, handling the first workflow.waiting, already sees the
            // decision and answers at once: RespondAsync now wakes an instance parked on an approval, so the run resumes without the second park.
            bool parkedOnceAtMost = secondPark.Count <= 1;
            bool storedByClaimant = secondPark.Count == 0 || secondPark[0].Process == claimer;
            s.Add("after the decision the bridge answers the request exactly once, and the run resumes with that answer",
                 answers.Count == 1 && answers[0].Result == ControlResultKind.Accepted, relied: null)
             .Add("the run parks again on the request, as AwaitingInput, at most once (N12 as read); when it does, the process that made the claim stores that workflow.waiting",
                 parkedOnceAtMost && storedByClaimant, relied: null)
             .Add("the bridge answers within one second of the workflow.waiting it handles", answers.Count == 1 && answers[0].Latency < TimeSpan.FromSeconds(1), relied: null);
        }
        else
        {
            s.Add("there is no second park: no workflow.waiting with AwaitingInput (N12 closed)", secondPark.Count == 0)
             .Add("one workflow.waiting in all, for the approval", waits.Count == 1)
             .Add("the turn is delivered its message again after the wake and gives the step the outcome as its answer, once",
                 rig.Stepper.Advances.Count(x => x.Step == 1 && x.Answers == 0) == 2 && rig.Stepper.Advances.Count(x => x.Step == 1 && x.Answers == 1) == 1);
        }

        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P5

    /// <summary>How often P5 repeats each case: 1,000 by design 08 §6; <c>PRISM_PROBE_REPETITIONS</c> lowers it for a quick local run.</summary>
    private static int Repetitions => int.TryParse(Environment.GetEnvironmentVariable("PRISM_PROBE_REPETITIONS"), out int n) && n > 0 ? n : 1000;

    [Theory]
    [InlineData(ApprovalShape.Port, "inside")]
    [InlineData(ApprovalShape.Node, "inside")]
    [InlineData(ApprovalShape.Port, "before-park")]
    [InlineData(ApprovalShape.Node, "before-park")]
    public async Task P5_a_decision_that_lands_before_the_park_is_kept(ApprovalShape shape, string when)
    {
        var s = new ProbeStatements("P5", $"{Tag(shape)}-{when}");
        var interceptor = new LookInterceptor();
        int heldWhileRunning = 0;
        ProbeGraphOptions options = Graph("p5-" + when, shape) with
        {
            AfterRaise = async (runtime, raised, ct) =>
            {
                var coordinator = (IApprovalService)runtime.Services!.GetService(typeof(IApprovalService))!;
                if (when == "inside")
                {
                    // Between RaiseAsync and the end of the superstep: the decision finds the instance running.
                    foreach (ApprovalRequest approval in raised)
                    {
                        await coordinator.ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve, DeciderIdOverride = "alice" },
                            null, ProbeStores.Tenant, ct);
                    }

                    var instances = (IInstanceStore)runtime.Services!.GetService(typeof(IInstanceStore))!;
                    WorkflowInstance current = (await instances.GetAsync(runtime.InstanceId, ct))!;
                    if (current.Status == InstanceStatus.Running && current.LeaseOwner is not null)
                    {
                        Interlocked.Increment(ref heldWhileRunning);
                    }
                    else
                    {
                        TestContext.Current.TestOutputHelper?.WriteLine($"after the decision inside: {current.Status} lease={current.LeaseOwner}");
                    }
                }
                else
                {
                    // Between the runner's look for pending approvals and its park: the next look of this instance returns what it saw, then
                    // the decision lands, then the runner writes its park.
                    interceptor.Arm(runtime.InstanceId, async () =>
                    {
                        foreach (ApprovalRequest approval in raised)
                        {
                            await coordinator.ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve, DeciderIdOverride = "alice" },
                                null, ProbeStores.Tenant, default);
                        }
                    });
                }
            }
        };
        await using ProbeRig rig = Create(options);
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A", new ReplicaOptions { Dispatcher = false, ApprovalStoreDecorator = interceptor.Wrap });

        int completedEarly = 0, stuck = 0, completed = 0, interposed = 0;
        for (int i = 0; i < Repetitions; i++)
        {
            string run = $"run-p5-{Tag(shape)}-{when}-{i}";
            string id = await rig.StartRunAsync(a, run, claimImmediately: false);
            InstanceStatus? end = await rig.DriveAsync(a, id, timeout: TimeSpan.FromSeconds(5));
            bool executed = rig.Stepper.Executions.Any(e => e.Run == run && e.Executed);
            if (end == InstanceStatus.Completed && executed)
            {
                completed++;
            }
            else if (end == InstanceStatus.Completed)
            {
                completedEarly++;
            }
            else
            {
                stuck++;
                if (stuck == 1)
                {
                    WorkflowInstance current = await rig.Stores.InstanceAsync(id);
                    TestContext.Current.TestOutputHelper?.WriteLine($"stuck {run}: {current.Status} lease={current.LeaseOwner} fired={interceptor.Fired(id)} events: "
                        + string.Join(", ", (await rig.Stores.EventsAsync(id)).Select(e => e.EventType + (e.EventType == WorkflowEventTypes.WorkflowWaiting ? e.PayloadJson : ""))));
                }
            }

            if (interceptor.Fired(id))
            {
                interposed++;
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{Repetitions} repetitions: {completed} completed, {completedEarly} early, {stuck} stuck, {interposed} interposed, {heldWhileRunning} held");
        s.Add("the run resumes and completes with the tool executed, every time the case is repeated (1,000 times by default)", completed == Repetitions)
         .Add("the instance is never Completed without the gated call (never early)", completedEarly == 0)
         .Add("no instance is left parked with its decision taken (N13 closed: the runner looks again after it parks)", stuck == 0);
        if (when == "inside")
        {
            s.Add("a decision taken while the runner holds the instance leaves it Running under its lease (N14 closed: the wake is conditional)", heldWhileRunning == Repetitions);
        }
        else
        {
            s.Add("the decision landed between the runner's look and its park every time", interposed == Repetitions);
        }

        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P6

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P6_a_rejection_reaches_the_turn_as_data(ApprovalShape shape)
    {
        var s = new ProbeStatements("P6", Tag(shape));
        await using ProbeRig rig = Create(Graph("p6", shape));
        rig.Stepper.LastStep = 2;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p6-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);

        DecisionResult rejected = await DecideAsync(a, (await rig.SingleApprovalAsync(id)).ApprovalId, ApprovalOutcomeKind.Reject, comment: "not today");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        WorkflowInstance instance = await rig.Stores.InstanceAsync(id);
        ToolExecution? result = rig.Stepper.Executions.SingleOrDefault();

        s.Add("the rejection is accepted", rejected.Kind == DecisionResultKind.Accepted)
         .Add("the instance is not DeadStopped: it continues to step 2 and completes", completed && instance.Status != InstanceStatus.DeadStopped && rig.Stepper.CommittedCount() == 2)
         .Add("the call does not execute; its result is the rejection, with the decider and the comment",
             result is { Executed: false, Rejection: "rejected by alice: not today" });
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P7

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P7_the_same_subject_is_approved_again_in_a_later_step(ApprovalShape shape)
    {
        var s = new ProbeStatements("P7", Tag(shape));
        await using ProbeRig rig = Create(Graph("p7", shape));
        rig.Stepper.LastStep = 2;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        rig.Stepper.Script(2, new StepScript.Calls([Call("c2")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p7-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        ApprovalRequest first = await rig.SingleApprovalAsync(id);

        await DecideAsync(a, first.ApprovalId, ApprovalOutcomeKind.Approve);
        bool secondRaised = await ProbeStores.WaitUntilAsync(async () => (await rig.Stores.ApprovalsAsync(id)).Count == 2);
        bool parkedAgain = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(300);
        ApprovalRequest second = await rig.SingleApprovalAsync(id, x => x.ApprovalId != first.ApprovalId);
        bool waitsForItsOwn = (await rig.Stores.InstanceAsync(id)).Status == InstanceStatus.AwaitingApproval && rig.Stepper.CommittedCount() == 1;

        await DecideAsync(a, second.ApprovalId, ApprovalOutcomeKind.Approve);
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);

        s.Add("the second call of the tool, in step 2, raises a second approval under the same subject", secondRaised && second.ExecutorId == first.ExecutorId && second.ExecutorId == "tool:refund")
         .Add("the run parks again and waits for the second approval's own decision", parkedAgain && waitsForItsOwn && second.State == ApprovalState.Pending)
         .Add("after it, the run completes, with the tool executed once in each step", completed && rig.Stepper.Executions.Count(e => e.Executed) == 2
             && rig.Stepper.Executions.Select(e => e.Step).Order().SequenceEqual([1, 2]));
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------- P8

    [Theory]
    [InlineData(ApprovalShape.Port, RejectionAction.DeadStop, NodeRaise.Batched)]
    [InlineData(ApprovalShape.Port, RejectionAction.ReturnToNode, NodeRaise.Batched)]
    [InlineData(ApprovalShape.Node, RejectionAction.DeadStop, NodeRaise.Batched)]
    [InlineData(ApprovalShape.Node, RejectionAction.DeadStop, NodeRaise.Helper)]
    public async Task P8_several_approvals_in_one_step_resume_the_run_once_after_the_last(ApprovalShape shape, RejectionAction portRejection, NodeRaise nodeRaise)
    {
        string variant = shape == ApprovalShape.Port
            ? $"port-{(portRejection == RejectionAction.DeadStop ? "deadstop" : "returntonode")}"
            : nodeRaise == NodeRaise.Batched ? "node" : "node-helper";
        var s = new ProbeStatements("P8", variant);
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        ApprovalOutcomeKind[] decisions = [ApprovalOutcomeKind.Approve, ApprovalOutcomeKind.Reject, ApprovalOutcomeKind.Approve];
        await using ProbeRig rig = Create(Graph("p8-" + variant, shape) with { PortOnRejection = portRejection, NodeRaise = nodeRaise });
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c0"), Call("c1"), Call("c2")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");

        int resumedOnce = 0, completedAll = 0, earlyWakes = 0, eachOnce = 0;
        var stuckOrders = new List<string>();
        foreach (int[] order in orders)
        {
            string run = $"run-p8-{variant}-{string.Concat(order)}";
            string id = await rig.StartRunAsync(a, run);
            await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);

            // The step's three approvals, once all are listed: a fixed pause after the park found fewer under load (the integration pass of
            // 2026-12-24, second). A park that never lists three fails the case below, at the missing approval.
            await ProbeStores.WaitUntilAsync(async () => (await rig.Stores.ApprovalsAsync(id)).Count >= 3, TimeSpan.FromSeconds(5));
            IReadOnlyList<ApprovalRequest> approvals = [.. (await rig.Stores.ApprovalsAsync(id)).OrderBy(x => AgentTurnExecutor.RequestIdOf(x), StringComparer.Ordinal)];
            for (int k = 0; k < order.Length; k++)
            {
                int which = order[k];
                await DecideAsync(a, approvals[which].ApprovalId, decisions[which], comment: "no");
                if (k < order.Length - 1)
                {
                    await Task.Delay(150);
                    if ((await rig.Stores.InstanceAsync(id)).Status != InstanceStatus.AwaitingApproval)
                    {
                        earlyWakes++;
                    }
                }
            }

            bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed, TimeSpan.FromSeconds(4));
            if (completed)
            {
                completedAll++;
            }
            else
            {
                stuckOrders.Add($"{string.Concat(order)}:{(await rig.Stores.InstanceAsync(id)).Status}");
                await a.Control.CancelAsync(id, "stuck", null, ProbeStores.Tenant, default);
            }

            if (rig.Stepper.Advances.Count(x => x.Run == run && x.Step == 1 && x.Answers == 3) == 1)
            {
                resumedOnce++;
            }

            var results = rig.Stepper.Executions.Where(e => e.Run == run).ToList();
            if (results.Count == 3 && results.Select(e => e.CallId).Distinct().Count() == 3 && results.Count(e => e.Executed) == 2)
            {
                eachOnce++;
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"stuck: {string.Join(", ", stuckOrders)}");
        bool? relied = variant == "node" ? true : null;
        s.Add("in every order of three decisions (two approvals, one rejection), the run completes", completedAll == orders.Length, relied)
         .Add("no decision before the last wakes the instance", earlyWakes == 0, relied)
         .Add("the step resumes once, with the three answers", resumedOnce == orders.Length, relied)
         .Add("each call has one result: the two approved execute once, the rejected one does not", eachOnce == orders.Length, relied);
        await s.VerifyAsync();
    }

    [Fact]
    public async Task P8_RequestApprovalAsync_asks_the_run_to_halt_before_it_returns()
    {
        var s = new ProbeStatements("P8", "halt");
        bool parkedWhileNodeRan = false;
        ProbeGraphOptions options = Graph("p8-halt", ApprovalShape.Node) with
        {
            NodeRaise = NodeRaise.Helper,
            AfterRaise = async (runtime, _, _) =>
            {
                var instances = (IInstanceStore)runtime.Services!.GetService(typeof(IInstanceStore))!;
                parkedWhileNodeRan = await ProbeStores.WaitUntilAsync(async () =>
                    (await instances.GetAsync(runtime.InstanceId, default))!.Status != InstanceStatus.Running, TimeSpan.FromSeconds(3));
            }
        };
        await using ProbeRig rig = Create(options);
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p8-halt");
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(200);

        s.Add("after RequestApprovalAsync returns null the run parks while the node is still running: a node raises every approval of a step before it asks to halt",
            parkedWhileNodeRan, relied: null);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P10

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P10_an_approval_with_modification_delivers_the_modified_input_unchanged(ApprovalShape shape)
    {
        var s = new ProbeStatements("P10", Tag(shape));
        const string edited = """{ "amount" : 450,  "note": "halved by the approver", "lines": [1, 2.50, "ü"] }""";
        await using ProbeRig rig = Create(Graph("p10", shape), Graph("p10-fixed", shape, Rule() with { AllowModification = false }));
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");

        string id = await rig.StartRunAsync(a, "run-p10-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        DecisionResult modified = await DecideAsync(a, (await rig.SingleApprovalAsync(id)).ApprovalId, ApprovalOutcomeKind.ApproveWithModification, modifiedJson: edited);
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        ToolExecution? execution = rig.Stepper.Executions.SingleOrDefault(e => e.Run == "run-p10-" + Tag(shape));

        string fixedId = await rig.StartRunAsync(a, "run-p10-fixed-" + Tag(shape), graph: rig.Graphs[1]);
        await rig.Stores.WaitForStatusAsync(fixedId, InstanceStatus.AwaitingApproval);
        DecisionResult refused = await DecideAsync(a, (await rig.SingleApprovalAsync(fixedId)).ApprovalId, ApprovalOutcomeKind.ApproveWithModification, modifiedJson: edited);

        s.Add("the decision with modification is accepted where the gate allows it", modified.Kind == DecisionResultKind.Accepted)
         .Add("the edited arguments reach the tool unchanged, byte for byte", completed && execution is { Executed: true } && execution.ArgumentsJson == edited)
         .Add("where the gate does not allow it, the modification is refused (InvalidModification)", refused.Kind == DecisionResultKind.InvalidModification);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P11

    [Theory]
    [InlineData(ApprovalShape.Port, ExpiryAction.Reject)]
    [InlineData(ApprovalShape.Node, ExpiryAction.Reject)]
    [InlineData(ApprovalShape.Port, ExpiryAction.DeadStop)]
    [InlineData(ApprovalShape.Node, ExpiryAction.DeadStop)]
    public async Task P11_an_expiry_with_Reject_wakes_the_run_and_with_DeadStop_ends_it(ApprovalShape shape, ExpiryAction onExpiry)
    {
        string variant = $"{Tag(shape)}-{onExpiry.ToString().ToLowerInvariant()}";
        var s = new ProbeStatements("P11", variant);
        await using ProbeRig rig = Create(Graph("p11-" + variant, shape, Rule() with { Expiry = TimeSpan.FromMilliseconds(300), OnExpiry = onExpiry }));
        rig.Stepper.LastStep = 2;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p11-" + variant);
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(400);

        int swept = await a.Approvals.SweepExpiredAsync(default);
        bool ended = await rig.Stores.WaitForAnyStatusAsync(id, [InstanceStatus.Completed, InstanceStatus.DeadStopped, InstanceStatus.Failed]);
        WorkflowInstance instance = await rig.Stores.InstanceAsync(id);
        ApprovalRequest approval = await rig.SingleApprovalAsync(id);
        IReadOnlyList<EventEnvelope> expired = await rig.EventsAsync(id, WorkflowEventTypes.ApprovalExpired);
        ToolExecution? result = rig.Stepper.Executions.SingleOrDefault();

        s.Add("the expiry sweep applies the gate's action to the approval", swept == 1 && ended)
         .Add("approval.expired is stored", expired.Count == 1);
        if (onExpiry == ExpiryAction.Reject)
        {
            s.Add("the approval ends Rejected, and the run continues with the call's result \"the approval expired\"",
                approval.State == ApprovalState.Rejected && instance.Status == InstanceStatus.Completed && result is { Executed: false, Rejection: "the approval expired" });
        }
        else if (shape == ApprovalShape.Port)
        {
            s.Add("a gate's DeadStop on an approval no node asked for ends the instance DeadStopped, reason ApprovalExpired",
                approval.State == ApprovalState.Expired && instance.Status == InstanceStatus.DeadStopped && instance.TerminalReason == "ApprovalExpired", relied: null);
        }
        else
        {
            s.Add("DeadStop on an approval raised from inside a node does not end the instance: the node receives Expired and decides",
                approval.State == ApprovalState.Expired && instance.Status == InstanceStatus.Completed && result is { Executed: false, Rejection: "the approval expired" });
        }

        await s.VerifyAsync();
    }

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P11_an_escalating_approval_is_handed_to_the_escalation_assignees_with_a_new_window(ApprovalShape shape)
    {
        var s = new ProbeStatements("P11", Tag(shape) + "-escalate");
        ApprovalGate rule = Rule("alice") with
        {
            Expiry = TimeSpan.FromMilliseconds(300),
            OnExpiry = ExpiryAction.Escalate,
            EscalationAssignees = ["dave"],
            EscalationWindow = TimeSpan.FromHours(1)
        };
        await using ProbeRig rig = Create(Graph("p11-escalate", shape, rule));
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p11-escalate-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(400);

        await a.Approvals.SweepExpiredAsync(default);
        ApprovalRequest escalated = await rig.SingleApprovalAsync(id);
        bool stillParked = (await rig.Stores.InstanceAsync(id)).Status == InstanceStatus.AwaitingApproval;
        IReadOnlyList<EventEnvelope> events = await rig.EventsAsync(id, WorkflowEventTypes.ApprovalEscalated);
        DecisionResult byDave = await DecideAsync(a, escalated.ApprovalId, ApprovalOutcomeKind.Approve, decider: "dave");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);

        s.Add("on its first expiry the approval stays pending, assigned to the escalation assignees as well (N2 closed)",
            escalated.State == ApprovalState.Pending && escalated.Assignees.Contains("dave") && escalated.EscalatedOnce && stillParked)
         .Add("its window is extended by the escalation window, and approval.escalated is stored",
             escalated.ExpiresAt - escalated.CreatedAt > TimeSpan.FromMinutes(59) && events.Count == 1)
         .Add("an escalation assignee's decision is accepted and the run completes", byDave.Kind == DecisionResultKind.Accepted && completed);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P16

    [Theory]
    [InlineData(ApprovalShape.Node, PortRaise.AdoptByView)]
    [InlineData(ApprovalShape.Port, PortRaise.Plain)]
    [InlineData(ApprovalShape.Port, PortRaise.Keyed)]
    [InlineData(ApprovalShape.Port, PortRaise.AdoptByView)]
    public async Task P16_a_superstep_replayed_after_the_raise_finds_the_approval_it_raised(ApprovalShape shape, PortRaise raise)
    {
        string variant = shape == ApprovalShape.Node ? "node" : $"port-{raise.ToString().ToLowerInvariant()}";
        var s = new ProbeStatements("P16", variant);
        bool block = true;
        var raisedOnA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ProbeGraphOptions options = Graph("p16-" + variant, shape) with
        {
            PortRaise = raise,
            AfterRaise = async (_, _, ct) =>
            {
                if (block)
                {
                    raisedOnA.TrySetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                }
            }
        };
        await using ProbeRig rig = Create(options);
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1"), Call("c2")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p16-" + variant);
        (await WithinAsync(raisedOnA.Task, TimeSpan.FromSeconds(10))).Should().BeTrue();
        int raisedBeforeStop = (await rig.Stores.ApprovalsAsync(id)).Count;

        a.Kill();
        block = false;
        ProbeReplica b = await rig.StartReplicaAsync("B");
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        await Task.Delay(300);
        IReadOnlyList<ApprovalRequest> approvals = await rig.Stores.ApprovalsAsync(id);
        foreach (ApprovalRequest approval in approvals.Where(x => x.State == ApprovalState.Pending))
        {
            await DecideAsync(b, approval.ApprovalId, ApprovalOutcomeKind.Approve);
        }

        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        bool once = approvals.Count == 2 && approvals.Select(AgentTurnExecutor.RequestIdOf).Distinct().Count() == 2;
        s.Add("the process stopped after both calls' approvals were raised and before the superstep ended", raisedBeforeStop == 2, relied: null)
         .Add("after the replay on another process there is one approval for each call", once, relied: shape == ApprovalShape.Node || raise != PortRaise.Plain ? true : null)
         .Add("the run completes, with each call executed once", completed && rig.Stepper.Executions.Count(e => e.Executed) == 2,
             relied: shape == ApprovalShape.Node || raise != PortRaise.Plain ? true : null);
        await s.VerifyAsync();
    }
}

/// <summary>
/// Wraps the approval store of one process. Armed for an instance, the next <c>ListForInstanceAsync</c> of that instance returns what it
/// read, after running the armed action: what the runner sees is then older than what the store holds when it writes its park.
/// </summary>
internal sealed class LookInterceptor
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Func<Task>> _armed = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _fired = new(StringComparer.Ordinal);

    public void Arm(string instanceId, Func<Task> action) => _armed[instanceId] = action;

    public bool Fired(string instanceId) => _fired.ContainsKey(instanceId);

    public IApprovalStore Wrap(IApprovalStore inner) => new Store(inner, this);

    private sealed class Store(IApprovalStore inner, LookInterceptor owner) : IApprovalStore
    {
        public async ValueTask<IReadOnlyList<ApprovalRequest>> ListForInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            IReadOnlyList<ApprovalRequest> seen = await inner.ListForInstanceAsync(instanceId, cancellationToken);
            if (owner._armed.TryRemove(instanceId, out Func<Task>? action))
            {
                await action();
                owner._fired.TryAdd(instanceId, 0);
            }

            return seen;
        }

        public ValueTask<ApprovalRequest> CreateAsync(ApprovalRequest request, CancellationToken cancellationToken) => inner.CreateAsync(request, cancellationToken);

        public ValueTask<ApprovalRequest?> GetAsync(string approvalId, CancellationToken cancellationToken) => inner.GetAsync(approvalId, cancellationToken);

        public ValueTask<IReadOnlyList<ApprovalRequest>> QueryPendingAsync(string? tenantId, IReadOnlyList<string>? assignees, int limit, CancellationToken cancellationToken)
            => inner.QueryPendingAsync(tenantId, assignees, limit, cancellationToken);

        public ValueTask<IReadOnlyList<ApprovalRequest>> ClaimExpiredAsync(DateTimeOffset now, int max, CancellationToken cancellationToken)
            => inner.ClaimExpiredAsync(now, max, cancellationToken);

        public ValueTask<bool> TryRecordDecisionAsync(string approvalId, ApprovalDecision decision, ApprovalState? newState, CancellationToken cancellationToken)
            => inner.TryRecordDecisionAsync(approvalId, decision, newState, cancellationToken);

        public ValueTask<IReadOnlyList<ApprovalDecision>> GetDecisionsAsync(string approvalId, CancellationToken cancellationToken)
            => inner.GetDecisionsAsync(approvalId, cancellationToken);

        public ValueTask<bool> TrySetStateAsync(string approvalId, ApprovalState state, CancellationToken cancellationToken)
            => inner.TrySetStateAsync(approvalId, state, cancellationToken);

        public ValueTask CancelForInstanceAsync(string instanceId, CancellationToken cancellationToken) => inner.CancelForInstanceAsync(instanceId, cancellationToken);

        public ValueTask<bool> TryEscalateAsync(string approvalId, IReadOnlyList<string> assignees, DateTimeOffset expiresAt, CancellationToken cancellationToken)
            => inner.TryEscalateAsync(approvalId, assignees, expiresAt, cancellationToken);

        public ValueTask<ApprovalRequest?> FindByIdempotencyKeyAsync(string instanceId, string idempotencyKey, CancellationToken cancellationToken)
            => inner.FindByIdempotencyKeyAsync(instanceId, idempotencyKey, cancellationToken);
    }
}
