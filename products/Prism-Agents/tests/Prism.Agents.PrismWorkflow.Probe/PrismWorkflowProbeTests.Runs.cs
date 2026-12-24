using System.Diagnostics;
using System.Text.Json;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using static Prism.Agents.PrismWorkflow.Probe.ProbeRig;

namespace Prism.Agents.PrismWorkflow.Probe;

public sealed partial class PrismWorkflowProbeTests
{
    // ------------------------------------------------------------------------------------------------------------------------------- P9

    [Fact]
    public async Task P9_a_gate_declaration_is_listed_configured_by_a_tenant_and_applied_to_the_next_call()
    {
        var s = new ProbeStatements("P9");
        var tools = new Dictionary<string, ApprovalGate>
        {
            ["refund"] = Rule("alice"),
            ["search"] = new() { Mode = ExecutionMode.Autonomous },
            ["wire"] = Rule("alice") with { Locked = true }
        };
        await using ProbeRig rig = Create(
            new ProbeGraphOptions { Name = "agent.p9", Tools = tools },
            new ProbeGraphOptions { Name = "agent.p9-gated-turn", Tools = tools, UngatedTurn = false });
        rig.Stepper.LastStep = 1;
        ProbeReplica a = await rig.StartReplicaAsync("A");
        IGateConfigurationService config = a.GateConfiguration;

        GateConfigResult nodes = await config.GetNodesAsync("agent.p9", null, ProbeStores.Tenant, default);
        IReadOnlyList<ExecutorNodeDto> listed = nodes.Nodes?.Nodes ?? [];
        bool declarationsListed = new[] { "tool:refund", "tool:search", "tool:wire" }.All(t => listed.Any(n => n.ExecutorId == t && n.Configurable));
        bool turnNotConfigurable = listed.Any(n => n.ExecutorId == "turn" && !n.Configurable);
        s.Add("GetNodesAsync lists each Gate<ToolPolicySubject> declaration, with no message ever sent to it, as configurable", nodes.Kind == GateConfigResultKind.Ok && declarationsListed)
         .Add("the locked declaration is listed as locked", listed.Any(n => n.ExecutorId == "tool:wire" && n.Locked));

        // A tenant tightens an autonomous tool: the next call waits.
        GateConfigResult tightened = await config.SetNodesAsync("agent.p9", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["tool:search"] = new("requireApproval", Assignees: ["alice"]) }, null, default);
        ApprovalGate? stored = await rig.Stores.GatePolicies.FindAsync(ProbeStores.Tenant, "agent.p9", "1.0.0", "tool:search", null, default);
        rig.Stepper.Script(1, new StepScript.Calls([Call("s1", "search", """{"q":"x"}""")]));
        string first = await rig.StartRunAsync(a, "run-p9-search");
        bool waited = await rig.Stores.WaitForStatusAsync(first, InstanceStatus.AwaitingApproval);
        ApprovalRequest searchApproval = await rig.SingleApprovalAsync(first);
        await DecideAsync(a, searchApproval.ApprovalId, ApprovalOutcomeKind.Approve);
        bool firstDone = await rig.Stores.WaitForStatusAsync(first, InstanceStatus.Completed);
        s.Add("a tenant's policy for a declaration is accepted", tightened.Kind == GateConfigResultKind.Ok)
         .Add("IGatePolicyStore.FindAsync returns it", stored is { Mode: ExecutionMode.RequireApproval })
         .Add("the next call of that tool waits for approval under its subject", waited && searchApproval.ExecutorId == "tool:search" && firstDone);

        // A tenant relaxes a tool its author did not lock: the next call does not wait.
        GateConfigResult relaxed = await config.SetNodesAsync("agent.p9", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["tool:refund"] = new("autonomous") }, null, default);
        rig.Stepper.Script(1, new StepScript.Calls([Call("r1")]));
        string second = await rig.StartRunAsync(a, "run-p9-refund");
        bool secondDone = await rig.Stores.WaitForStatusAsync(second, InstanceStatus.Completed);
        s.Add("a tenant may relax an unlocked rule: the next call runs without approval",
            relaxed.Kind == GateConfigResultKind.Ok && secondDone && (await rig.Stores.ApprovalsAsync(second)).Count == 0);

        // A locked rule: relaxing is refused; a policy that reached the store anyway is reconciled back to the floor.
        GateConfigResult refused = await config.SetNodesAsync("agent.p9", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["tool:wire"] = new("autonomous") }, null, default);
        GateConfigResult reassigned = await config.SetNodesAsync("agent.p9", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["tool:wire"] = new("requireApproval", Assignees: ["bob"]) }, null, default);
        await rig.Stores.GatePolicies.SetAsync(ProbeStores.Tenant, "agent.p9", "1.0.0", "tool:wire", new ApprovalGate { Mode = ExecutionMode.Autonomous }, default);
        ApprovalGate floor = GatePolicyRules.Reconcile(tools["wire"], new ApprovalGate { Mode = ExecutionMode.RequireApproval, Assignees = ["bob"], Expiry = TimeSpan.FromDays(3) });
        rig.Stepper.Script(1, new StepScript.Calls([Call("w1", "wire")]));
        string third = await rig.StartRunAsync(a, "run-p9-wire");
        bool wireWaited = await rig.Stores.WaitForStatusAsync(third, InstanceStatus.AwaitingApproval);
        s.Add("relaxing a locked rule is refused", refused.Kind == GateConfigResultKind.Rejected)
         .Add("removing a locked rule's assignee is refused, and reconciliation keeps the assignees and the expiry (N4 closed)",
             reassigned.Kind == GateConfigResultKind.Rejected && floor.Assignees.Contains("alice") && floor.Expiry == TimeSpan.FromHours(1))
         .Add("an autonomous policy that reached the store for a locked rule is reconciled back: the call still waits", wireWaited);

        // N16: the turn takes no tenant policy when it is bound with UngatedNode; bound with Node it does.
        GateConfigResult onUngatedTurn = await config.SetNodesAsync("agent.p9", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["turn"] = new("requireApproval") }, null, default);
        GateConfigResult onGatedTurn = await config.SetNodesAsync("agent.p9-gated-turn", null, ProbeStores.Tenant,
            new Dictionary<string, ExecutionPolicyDto> { ["turn"] = new("requireApproval") }, null, default);
        s.Add("a policy for the turn bound with UngatedNode is refused, and the turn is listed as not configurable (N16 closed)",
            onUngatedTurn.Kind == GateConfigResultKind.NotConfigurable && turnNotConfigurable)
         .Add("bound with Node, as design 08 §3.3 had it, a policy for the turn is accepted (N16 as read)", onGatedTurn.Kind == GateConfigResultKind.Ok, relied: null);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P12

    [Fact]
    public async Task P12_a_stop_during_a_step_leaves_the_run_claimable_at_the_next_step_boundary()
    {
        var s = new ProbeStatements("P12");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p12" });
        rig.Stepper.LastStep = 6;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Stepper.Hook(4, async (_, _) =>
        {
            reached.TrySetResult();
            await release.Task;
        });

        ProbeReplica a = await rig.StartReplicaAsync("A", new ReplicaOptions { DrainGraceSeconds = 20 });
        string id = await rig.StartRunAsync(a, "run-p12");
        (await WithinAsync(reached.Task, TimeSpan.FromSeconds(10))).Should().BeTrue();
        var watch = Stopwatch.StartNew();
        Task stopping = a.StopAsync();
        await Task.Delay(300);
        bool stillRunningDuringDrain = (await rig.Stores.InstanceAsync(id)).Status == InstanceStatus.Running;
        release.SetResult();
        await stopping;
        TimeSpan stopTook = watch.Elapsed;
        WorkflowInstance afterStop = await rig.Stores.InstanceAsync(id);
        IReadOnlyList<EventEnvelope> yielded = await rig.EventsAsync(id, WorkflowEventTypes.WorkflowYielded);

        ProbeReplica b = await rig.StartReplicaAsync("B");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        StepAdvance? firstOnB = rig.Stepper.Advances.FirstOrDefault(x => x.Host == "B");

        s.Add("the drain lets the step in flight finish (the instance is still Running while step 4 is held)", stillRunningDuringDrain)
         .Add("after the stop the instance is claimable (Dispatchable, no lease) at a checkpoint, without the turn waiting at the boundary (N8 closed)",
             afterStop.Status == InstanceStatus.Dispatchable && afterStop.LeaseOwner is null && afterStop.LatestCheckpointId is not null)
         .Add("workflow.yielded is stored", yielded.Count == 1)
         .Add("the stop returns as soon as the step ends, well inside the grace period", stopTook < TimeSpan.FromSeconds(10))
         .Add("another process resumes at step 5", completed && firstOnB?.Step == 5)
         .Add("no step ran twice: each of steps 1 to 6 was advanced once and called the model once",
             Enumerable.Range(1, 6).All(n => rig.Stepper.AdvancesOf(n) == 1 && rig.Stepper.ModelCalls(n) == 1));
        await s.VerifyAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P12_a_process_without_the_dispatcher_needs_the_host_s_own_shutdown_hook(bool hook)
    {
        var s = new ProbeStatements("P12", hook ? "starter-hook" : "starter");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p12-starter" });
        rig.Stepper.LastStep = 4;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hold = true;
        rig.Stepper.Hook(2, async (_, ct) =>
        {
            if (hold)
            {
                reached.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
        });

        // The role Starter of design 08 §3.1: no dispatcher, so no drain; runs are claimed directly with ClaimImmediately.
        ProbeReplica starter = await rig.StartReplicaAsync("S", new ReplicaOptions { Dispatcher = false, StarterYieldOnStop = hook });
        string id = await rig.StartRunAsync(starter, "run-p12-starter", claimImmediately: true);
        (await WithinAsync(reached.Task, TimeSpan.FromSeconds(10))).Should().BeTrue();
        Task stopping = starter.StopAsync();
        await Task.Delay(300);
        if (hook)
        {
            release.TrySetResult();
        }

        await stopping;
        WorkflowInstance afterStop = await rig.Stores.InstanceAsync(id);
        hold = false;
        starter.Kill();   // the process exits
        ProbeReplica b = await rig.StartReplicaAsync("B");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        StepAdvance? firstOnB = rig.Stepper.Advances.FirstOrDefault(x => x.Host == "B");

        if (hook)
        {
            s.Add("with a hook that asks the runs to yield (DispatcherService.RequestYieldAll) and waits, the run yields after step 2, and the next process resumes at step 3",
                afterStop.Status == InstanceStatus.Dispatchable && completed && firstOnB?.Step == 3 && rig.Stepper.ModelCalls(2) == 1);
        }
        else
        {
            s.Add("without a hook, the stop does not touch a run the process claimed directly: it is still Running under the process's lease",
                afterStop.Status == InstanceStatus.Running && afterStop.LeaseOwner == "S", relied: null)
             .Add("when the process then exits, the step in flight is cancelled, and the next process advances step 2 again",
                 completed && firstOnB?.Step == 2 && rig.Stepper.ModelCalls(2) == 2, relied: null);
        }

        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P13

    [Fact]
    public async Task P13_llm_events_from_a_host_executor_reach_a_live_reader_and_the_store_as_design_08_says()
    {
        var s = new ProbeStatements("P13");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p13", EmitTelemetry = true });
        rig.Stepper.LastStep = 2;
        ProbeReplica a = await rig.StartReplicaAsync("A", new ReplicaOptions { Dispatcher = false });
        string id = await rig.StartRunAsync(a, "run-p13", claimImmediately: false);

        using var reading = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var live = new List<EventEnvelope>();
        Task reader = Task.Run(async () =>
        {
            try
            {
                await foreach (EventEnvelope e in rig.Stores.Bus.SubscribeAsync(id, reading.Token))
                {
                    lock (live)
                    {
                        live.Add(e);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        await Task.Delay(100);
        await rig.DriveAsync(a, id);
        await Task.Delay(200);
        await reading.CancelAsync();
        await reader;

        IReadOnlyList<EventEnvelope> stored = await rig.Stores.EventsAsync(id);
        List<EventEnvelope> seen;
        lock (live)
        {
            seen = [.. live];
        }

        s.Add("llm.delta reaches the live reader, with the sequence 0", seen.Count(e => e.EventType == WorkflowEventTypes.LlmDelta) == 2 && seen.Where(e => e.EventType == WorkflowEventTypes.LlmDelta).All(e => e.Sequence == 0))
         .Add("llm.delta is not stored", stored.All(e => e.EventType != WorkflowEventTypes.LlmDelta))
         .Add("llm.completed is stored, with its payload, and delivered live", stored.Count(e => e.EventType == WorkflowEventTypes.LlmCompleted) == 2
             && seen.Count(e => e.EventType == WorkflowEventTypes.LlmCompleted) == 2
             && Payload(stored.First(e => e.EventType == WorkflowEventTypes.LlmCompleted)).GetProperty("model").GetString() == "scripted")
         .Add("NotifyAsync(\"step.completed\") is stored as custom.step.completed", stored.Count(e => e.EventType == "custom.step.completed") == 2)
         .Add("the stored sequence is gap-free from 1", stored.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, stored.Count).Select(n => (long)n)))
         .Add("what the live reader saw of the stored events, it saw with their stored sequences",
             seen.Where(e => e.Sequence > 0).All(e => stored.Any(x => x.Sequence == e.Sequence && x.EventType == e.EventType)));
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P14

    [Fact]
    public async Task P14_the_engine_gives_what_TCK_RUNHOST_asks_of_a_durable_host()
    {
        var s = new ProbeStatements("P14");
        await using ProbeRig rig = Create(Graph("p14", ApprovalShape.Node));
        rig.Stepper.LastStep = 3;
        ProbeReplica a = await rig.StartReplicaAsync("A");

        // Start: the run id is the idempotency key.
        StartResult first = await a.StartRunAsync(rig.Graph, "run-p14-start", claimImmediately: false);
        StartResult again = await a.StartRunAsync(rig.Graph, "run-p14-start", claimImmediately: false);
        StartResult[] concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => a.StartRunAsync(rig.Graph, "run-p14-concurrent", claimImmediately: false)));
        Page<WorkflowInstance> byKey = await rig.Stores.Instances.QueryAsync(new InstanceQuery { TenantId = ProbeStores.Tenant, CorrelationId = "run-p14-concurrent" }, default);
        await rig.Stores.WaitForStatusAsync(first.Instance!.InstanceId, InstanceStatus.Completed);
        s.Add("a second start with the same run id is Duplicate and returns the first instance", again.Kind == StartResultKind.Duplicate && again.Instance?.InstanceId == first.Instance.InstanceId)
         .Add("eight concurrent starts with one run id create one instance, and each start returns it",
             byKey.Total == 1 && concurrent.All(r => r.IsSuccess && r.Instance?.InstanceId == byKey.Items[0].InstanceId));

        // Events: gap-free, from 1.
        IReadOnlyList<EventEnvelope> events = await rig.Stores.EventsAsync(first.Instance.InstanceId);
        s.Add("stored sequences are gap-free and start at 1", events.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, events.Count).Select(n => (long)n)));

        // Cancel while parked.
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        string parked = await rig.StartRunAsync(a, "run-p14-cancel-parked");
        await rig.Stores.WaitForStatusAsync(parked, InstanceStatus.AwaitingApproval);
        ControlResult cancelParked = await a.Control.CancelAsync(parked, "operator", null, ProbeStores.Tenant, default);
        await Task.Delay(300);
        s.Add("a parked run is cancelled: Cancelled, its approval Cancelled, and it advances no further",
            cancelParked.IsSuccess && (await rig.Stores.InstanceAsync(parked)).Status == InstanceStatus.Cancelled
            && (await rig.SingleApprovalAsync(parked)).State == ApprovalState.Cancelled && rig.Stepper.AdvancesOf(2, "run-p14-cancel-parked") == 0);

        // Cancel while running: the step in flight observes it.
        rig.Stepper.Script(1, new StepScript.Answer());
        var inStep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stepCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Stepper.Hook(2, async (cursor, ct) =>
        {
            if (cursor.Run != "run-p14-cancel-running")
            {
                return;
            }

            inStep.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                stepCancelled.TrySetResult();
                throw;
            }
        });
        string running = await rig.StartRunAsync(a, "run-p14-cancel-running");
        await WithinAsync(inStep.Task, TimeSpan.FromSeconds(10));
        ControlResult cancelRunning = await a.Control.CancelAsync(running, "operator", null, ProbeStores.Tenant, default);
        bool observed = await WithinAsync(stepCancelled.Task, TimeSpan.FromSeconds(5));
        await Task.Delay(300);
        rig.Stepper.Unhook(2);
        s.Add("a running run is cancelled: the step in flight observes the cancellation, and the run advances no further",
            cancelRunning.IsSuccess && observed && (await rig.Stores.InstanceAsync(running)).Status == InstanceStatus.Cancelled
            && rig.Stepper.AdvancesOf(3, "run-p14-cancel-running") == 0);

        // Suspend while parked; a decision does not wake a suspended run; resume.
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        string suspended = await rig.StartRunAsync(a, "run-p14-suspend-parked");
        await rig.Stores.WaitForStatusAsync(suspended, InstanceStatus.AwaitingApproval);
        ControlResult suspend = await a.Control.SuspendAsync(suspended, "operator", null, ProbeStores.Tenant, default);
        await DecideAsync(a, (await rig.SingleApprovalAsync(suspended)).ApprovalId, ApprovalOutcomeKind.Approve);
        await Task.Delay(300);
        bool stayedSuspended = (await rig.Stores.InstanceAsync(suspended)).Status == InstanceStatus.Suspended;
        ControlResult resume = await a.Control.ResumeSuspendedAsync(suspended, "operator", null, ProbeStores.Tenant, default);
        bool resumedDone = await rig.Stores.WaitForStatusAsync(suspended, InstanceStatus.Completed);
        s.Add("a parked run is suspended; a decision while it is suspended does not wake it; ResumeSuspendedAsync does, and it completes",
            suspend.IsSuccess && stayedSuspended && resume.IsSuccess && resumedDone);

        // A node suspends its own instance as its last act (design 08 §3.3, read, not run).
        rig.Stepper.Script(1, new StepScript.Answer());
        rig.Stepper.Script(2, new StepScript.SuspendAfter("tenant suspended"));
        string self = await rig.StartRunAsync(a, "run-p14-self-suspend");
        bool selfSuspended = await rig.Stores.WaitForStatusAsync(self, InstanceStatus.Suspended);
        await Task.Delay(500);
        int step3Before = rig.Stepper.AdvancesOf(3, "run-p14-self-suspend");
        rig.Stepper.Script(2, new StepScript.Answer());
        await a.Control.ResumeSuspendedAsync(self, "operator", null, ProbeStores.Tenant, default);
        bool selfDone = await rig.Stores.WaitForStatusAsync(self, InstanceStatus.Completed);
        var selfAdvances = rig.Stepper.Advances.Where(x => x.Run == "run-p14-self-suspend").ToList();
        s.Add("a turn that suspends its own instance as its last act leaves it Suspended, with its step committed", selfSuspended && rig.Stepper.CommittedBy(2, "run-p14-self-suspend") is not null)
         .Add("no later step is advanced while it is suspended", step3Before == 0)
         .Add("after ResumeSuspendedAsync the same step is advanced again, as a replay, and the run completes",
             selfDone && selfAdvances.Count(x => x.Step == 2) == 2 && rig.Stepper.ModelCalls(2, "run-p14-self-suspend") == 1);

        // Tenancy: another tenant's run does not exist to the control service.
        rig.Stepper.Script(2, new StepScript.Answer());
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        string owned = await rig.StartRunAsync(a, "run-p14-tenant");
        await rig.Stores.WaitForStatusAsync(owned, InstanceStatus.AwaitingApproval);
        ControlResult[] foreign =
        [
            await a.Control.CancelAsync(owned, null, null, "tenant-b", default),
            await a.Control.SuspendAsync(owned, null, null, "tenant-b", default),
            await a.Control.ResumeSuspendedAsync(owned, null, null, "tenant-b", default),
            await a.Control.RespondAsync(owned, "any", JsonElement.Parse("{}"), null, "tenant-b", default)
        ];
        s.Add("cancel, suspend, resume and respond under another tenant are answered NotFound (N3 closed)", foreign.All(r => r.Kind == ControlResultKind.NotFound)
            && (await rig.Stores.InstanceAsync(owned)).Status == InstanceStatus.AwaitingApproval);

        // A retryable failure is retried with the same cursor; a failed end is not retried.
        rig.Stepper.Script(1, new StepScript.Answer());
        int failures = 0;
        rig.Stepper.Hook(2, (cursor, _) => cursor.Run == "run-p14-retry" && Interlocked.Increment(ref failures) == 1
            ? throw new TimeoutException("a store of Prism-Agents cannot be reached")
            : Task.CompletedTask);
        string retried = await rig.StartRunAsync(a, "run-p14-retry");
        bool retryScheduled = await ProbeStores.WaitUntilAsync(async () => (await rig.Stores.InstanceAsync(retried)).AttemptCount >= 1);
        bool retriedDone = await rig.Stores.WaitForStatusAsync(retried, InstanceStatus.Completed);
        rig.Stepper.Unhook(2);
        rig.Stepper.Script(2, new StepScript.Fail("limit.steps"));
        string failed = await rig.StartRunAsync(a, "run-p14-fail");
        bool deadStopped = await rig.Stores.WaitForStatusAsync(failed, InstanceStatus.DeadStopped);
        await Task.Delay(500);
        s.Add("a retryable exception from the stepper schedules a retry, and the step is advanced again with the same cursor",
            retryScheduled && retriedDone && rig.Stepper.AdvancesOf(2, "run-p14-retry") == 2 && rig.Stepper.CommittedCount("run-p14-retry") == 3)
         .Add("a step that ends the run failed dead-stops the instance and is not advanced again",
             deadStopped && rig.Stepper.AdvancesOf(2, "run-p14-fail") == 1);
        await s.VerifyAsync();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ P15

    [Theory]
    [InlineData(ApprovalShape.Port)]
    [InlineData(ApprovalShape.Node)]
    public async Task P15_the_sweep_s_transition_wakes_an_instance_left_parked_with_its_decision_taken(ApprovalShape shape)
    {
        var s = new ProbeStatements("P15", Tag(shape));
        await using ProbeRig rig = Create(Graph("p15", shape));
        rig.Stepper.LastStep = 1;
        rig.Stepper.Script(1, new StepScript.Calls([Call("c1")]));
        ProbeReplica a = await rig.StartReplicaAsync("A");
        string id = await rig.StartRunAsync(a, "run-p15-" + Tag(shape));
        await rig.Stores.WaitForStatusAsync(id, InstanceStatus.AwaitingApproval);
        ApprovalRequest approval = await rig.SingleApprovalAsync(id);

        // A decision stored without its wake: the state that N7 and N13 could leave behind.
        await rig.Stores.Approvals.TryRecordDecisionAsync(approval.ApprovalId, new ApprovalDecision
        {
            ApprovalId = approval.ApprovalId,
            DeciderId = "alice",
            Outcome = ApprovalOutcomeKind.Approve,
            DecidedAt = TimeProvider.System.GetUtcNow()
        }, ApprovalState.Approved, default);
        await Task.Delay(300);
        bool leftParked = (await rig.Stores.InstanceAsync(id)).Status == InstanceStatus.AwaitingApproval;

        // The sweep's transition (design 08 §4.2): Dispatchable, the lease cleared, through IInstanceStore.UpdateAsync.
        await rig.Stores.Instances.UpdateAsync(id, m => { m.Status = InstanceStatus.Dispatchable; m.ClearLease = true; }, default);
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        s.Add("a decision stored without its wake leaves the instance AwaitingApproval with nothing pending", leftParked)
         .Add("after the sweep's transition the instance is claimed, finds its decision and continues to the end",
             completed && rig.Stepper.Executions.Count(e => e.Executed) == 1);
        await s.VerifyAsync();
    }

    [Fact]
    public async Task P15_the_sweep_s_transition_made_while_a_runner_holds_the_instance_is_corrected_by_the_step_commit()
    {
        var s = new ProbeStatements("P15", "held");
        await using ProbeRig rig = Create(new ProbeGraphOptions { Name = "agent.p15-held" });
        rig.Stepper.LastStep = 4;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int entries = 0;
        rig.Stepper.Hook(2, async (_, _) =>
        {
            if (Interlocked.Increment(ref entries) == 1)
            {
                reached.TrySetResult();
                await release.Task;
            }
        });
        ProbeReplica a = await rig.StartReplicaAsync("A", new ReplicaOptions { Dispatcher = false });
        string id = await rig.StartRunAsync(a, "run-p15-held", claimImmediately: true);
        (await WithinAsync(reached.Task, TimeSpan.FromSeconds(10))).Should().BeTrue();

        await rig.Stores.Instances.UpdateAsync(id, m => { m.Status = InstanceStatus.Dispatchable; m.ClearLease = true; }, default);
        ProbeReplica b = await rig.StartReplicaAsync("B");
        bool completed = await rig.Stores.WaitForStatusAsync(id, InstanceStatus.Completed);
        release.SetResult();
        await Task.Delay(1500);
        WorkflowInstance end = await rig.Stores.InstanceAsync(id);

        s.Add("a second process claims the instance and enters the step the first one holds", rig.Stepper.Advances.Any(x => x.Host == "B" && x.Step == 2))
         .Add("the step commit lets one of them record the step: each step is committed once", rig.Stepper.CommittedCount() == 4 && rig.Stepper.CommittedBy(2) == "B")
         .Add("the run completes and stays Completed after the first process resumes and finds the step committed", completed && end.Status == InstanceStatus.Completed);
        await s.VerifyAsync();
    }
}
