using System.Collections.Concurrent;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Conformance;

/// <summary>An observer that records every resting state it is told of.</summary>
public sealed class RecordingRunObserver : IHostRunObserver
{
    private readonly ConcurrentQueue<HostRunState> _states = new();
    private readonly ConcurrentDictionary<(RunId Run, HostRunStatus Status), TaskCompletionSource> _told = new();

    /// <summary>The resting states of a run, in the order they were reported.</summary>
    public IReadOnlyList<HostRunState> For(RunId run) => [.. _states.Where(state => state.Run == run)];

    /// <summary>Completes once the observer has been told that the run rests in the status.</summary>
    public Task UntilToldAsync(RunId run, HostRunStatus status, CancellationToken cancellationToken) => Told(run, status).Task.WaitAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask OnRestingAsync(HostRunState state, CancellationToken cancellationToken)
    {
        _states.Enqueue(state);
        Told(state.Run, state.Status).TrySetResult();
        return ValueTask.CompletedTask;
    }

    private TaskCompletionSource Told(RunId run, HostRunStatus status) =>
        _told.GetOrAdd((run, status), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}

/// <summary>The fixture of <c>TCK-WORKFLOWHOST</c>: two replicas of the host on one store, both with the <c>runs</c> role.</summary>
public abstract class WorkflowHostFixture : ConformanceFixture
{
    /// <summary>The kit's workflows, which the replicas build their graphs from.</summary>
    public KitWorkflows Workflows { get; } = new();

    /// <summary>The observer the replicas tell of every resting state.</summary>
    public RecordingRunObserver Observer { get; } = new();

    /// <summary>The first replica.</summary>
    public abstract IWorkflowHost First { get; }

    /// <summary>The second replica, on the same store.</summary>
    public abstract IWorkflowHost Second { get; }

    /// <summary>How long a lease lasts, after which a replica takes over a run whose replica died.</summary>
    public virtual TimeSpan LeaseDuration => TimeSpan.FromSeconds(30);

    /// <summary>Kills the first replica, as a process that dies; <see cref="First"/> is a new replica afterwards.</summary>
    public abstract Task KillFirstAsync(CancellationToken cancellationToken);

    /// <summary>True when a process holds the run, false when none does, or null when the fixture cannot tell.</summary>
    public virtual bool? IsHeld(RunId run) => null;
}

/// <summary>
/// <c>TCK-WORKFLOWHOST</c> (design document 03, section 10): what every workflow host must do, on the kit's own
/// workflows. Events are in order with gap-free sequences and stored before they are delivered; an observer that joins
/// late replays, then follows, on another replica too; a request suspends the run and no process holds it; a reply
/// resumes it on another replica and a second reply is ignored; a run is cancelled while running and while suspended; a
/// run whose replica died is taken over from its last checkpoint without repeating finished supersteps; two replicas
/// never execute one run; a second start with the same run id is ignored; a detached start is picked up by a replica
/// with the runs role; the observer is told of every resting state; and a run of one workspace cannot be observed,
/// answered or cancelled from another.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the replicas.</typeparam>
public abstract class WorkflowHostConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : WorkflowHostFixture
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    private KitWorkflows Workflows => Fixture.Workflows;

    [Fact]
    public async Task Events__are_in_order_with_gap_free_sequences_and_stored_before_they_are_delivered()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Linear, value: 1);

        var events = await UntilRestAsync(Fixture.First, run, workspace);
        var replayed = await UntilRestAsync(Fixture.Second, run, workspace);
        var tail = await UntilRestAsync(Fixture.Second, run, workspace, after: 3);
        var state = await Fixture.First.GetStateAsync(run, workspace, Cancellation);

        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(number => (long)number));
        events[0].Kind.Should().Be(HostEventKinds.RunStarted);
        events.Should().OnlyContain(hostEvent => hostEvent.Run == run);
        Outputs(events).Should().ContainSingle().Which.GetProperty("value").GetInt32().Should().Be(3);
        replayed.Should().BeEquivalentTo(events, options => options.WithStrictOrdering().ComparingByMembers<JsonElement>().Excluding(hostEvent => hostEvent.Payload));
        tail.Select(hostEvent => hostEvent.Sequence).Should().Equal(events.Skip(3).Select(hostEvent => hostEvent.Sequence));
        state.Should().BeEquivalentTo(new { Status = HostRunStatus.Completed, LastSequence = (long)events.Count, Workspace = workspace });
        Workflows.Invocations(tag, "middle").Should().Be(1);
    }

    [Fact]
    public async Task A_branch_and_a_fan_out__deliver_their_outputs()
    {
        var (even, workspace, _) = await StartAsync(Fixture.First, KitWorkflows.Branch, value: 2);
        var (odd, _, _) = await StartAsync(Fixture.First, KitWorkflows.Branch, value: 3, workspace: workspace);
        var (fanOut, _, _) = await StartAsync(Fixture.First, KitWorkflows.FanOut, workspace: workspace);

        Outputs(await UntilRestAsync(Fixture.First, even, workspace)).Single().GetProperty("branch").GetString().Should().Be("even");
        Outputs(await UntilRestAsync(Fixture.First, odd, workspace)).Single().GetProperty("branch").GetString().Should().Be("odd");
        Outputs(await UntilRestAsync(Fixture.First, fanOut, workspace)).Select(output => output.GetProperty("side").GetString()).Should().BeEquivalentTo("left", "right");
    }

    [Fact]
    public async Task An_observer_that_joins_late__replays_then_follows__on_another_replica()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Slow);
        await Workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        var following = UntilRestAsync(Fixture.Second, run, workspace);
        Workflows.Release(tag);
        var events = await following;

        events[0].Sequence.Should().Be(1);
        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(number => (long)number));
        Outputs(events).Should().ContainSingle();
        (await Fixture.Second.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
    }

    [Fact]
    public async Task A_request__suspends_the_run__and_no_process_holds_it()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Request);

        var events = await UntilRestAsync(Fixture.First, run, workspace);
        var state = await Fixture.First.GetStateAsync(run, workspace, Cancellation);

        state!.Status.Should().Be(HostRunStatus.Suspended);
        var pending = state.Pending.Should().ContainSingle().Subject;
        pending.PortId.Should().Be(KitWorkflows.AskPort);
        pending.Payload.GetProperty("tag").GetString().Should().Be(tag);
        events.Select(hostEvent => hostEvent.Kind).Should().Contain(HostEventKinds.Request).And.EndWith(HostEventKinds.RunSuspended);
        events.Single(hostEvent => hostEvent.Kind == HostEventKinds.Request).Payload.GetProperty("requestId").GetString().Should().Be(pending.RequestId);
        Fixture.IsHeld(run).Should().NotBe(true, "a suspended run is held by no process");
        Fixture.Observer.For(run).Select(rested => rested.Status).Should().Equal(HostRunStatus.Suspended);
    }

    [Fact]
    public async Task A_reply__resumes_the_run_on_another_replica__and_a_second_reply_is_ignored()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Request);
        await UntilRestAsync(Fixture.First, run, workspace);
        await UntilToldAsync(run, HostRunStatus.Suspended);
        var request = (await Fixture.First.GetStateAsync(run, workspace, Cancellation))!.Pending.Single();

        await Fixture.Second.ReplyAsync(run, workspace, new HostReply(request.RequestId, KitWorkflows.Answer(tag, "yes")), Cancellation);
        var events = await UntilRestAsync(Fixture.Second, run, workspace);
        var completed = await Fixture.Second.GetStateAsync(run, workspace, Cancellation);
        await Fixture.First.ReplyAsync(run, workspace, new HostReply(request.RequestId, KitWorkflows.Answer(tag, "no")), Cancellation);
        var after = await Fixture.First.GetStateAsync(run, workspace, Cancellation);

        Outputs(events).Should().ContainSingle().Which.GetProperty("answer").GetString().Should().Be("yes");
        completed!.Status.Should().Be(HostRunStatus.Completed);
        completed.Pending.Should().BeEmpty();
        after.Should().BeEquivalentTo(completed);
        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(number => (long)number));
        Workflows.Invocations(tag, "start").Should().Be(1, "the superstep before the request is not repeated");
        Workflows.Invocations(tag, "finish").Should().Be(1);
        Fixture.Observer.For(run).Select(rested => rested.Status).Should().Equal(HostRunStatus.Suspended, HostRunStatus.Completed);
    }

    [Fact]
    public async Task A_run__is_cancelled_while_running_and_while_suspended()
    {
        var (running, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Slow);
        await Workflows.WaitUntilSlowStartedAsync(tag, Cancellation);
        var (suspended, _, other) = await StartAsync(Fixture.First, KitWorkflows.Request, workspace: workspace);
        await UntilRestAsync(Fixture.First, suspended, workspace);
        var request = (await Fixture.First.GetStateAsync(suspended, workspace, Cancellation))!.Pending.Single();

        await Fixture.Second.CancelAsync(running, workspace, Cancellation);
        await Fixture.Second.CancelAsync(suspended, workspace, Cancellation);
        var runningEvents = await UntilRestAsync(Fixture.First, running, workspace);
        var suspendedEvents = await UntilRestAsync(Fixture.First, suspended, workspace);
        await Fixture.First.ReplyAsync(suspended, workspace, new HostReply(request.RequestId, KitWorkflows.Answer(other, "late")), Cancellation);
        await Fixture.First.CancelAsync(suspended, workspace, Cancellation);

        foreach (var (run, events) in new[] { (running, runningEvents), (suspended, suspendedEvents) })
        {
            var state = await Fixture.First.GetStateAsync(run, workspace, Cancellation);
            state!.Status.Should().Be(HostRunStatus.Cancelled);
            state.LastSequence.Should().Be(events.Count, "a reply or cancel after the cancel adds nothing");
            events[^1].Kind.Should().Be(HostEventKinds.RunCancelled);
            Outputs(events).Should().BeEmpty();
            Fixture.Observer.For(run)[^1].Status.Should().Be(HostRunStatus.Cancelled);
        }

        Workflows.Invocations(tag, "finish").Should().Be(0);
        Workflows.Invocations(other, "finish").Should().Be(0);
    }

    [Fact]
    public async Task A_suspended_run__expires__and_a_run_that_does_not_wait_is_left_as_it_is()
    {
        var (suspended, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Request);
        await UntilRestAsync(Fixture.First, suspended, workspace);
        var request = (await Fixture.First.GetStateAsync(suspended, workspace, Cancellation))!.Pending.Single();
        var (finished, _, _) = await StartAsync(Fixture.First, KitWorkflows.Linear, workspace: workspace);
        await UntilRestAsync(Fixture.First, finished, workspace);

        await Fixture.Second.ExpireAsync(suspended, workspace, Cancellation);
        await Fixture.Second.ExpireAsync(finished, workspace, Cancellation);
        var events = await UntilRestAsync(Fixture.First, suspended, workspace);
        await Fixture.First.ReplyAsync(suspended, workspace, new HostReply(request.RequestId, KitWorkflows.Answer(tag, "late")), Cancellation);
        var expired = await Fixture.First.GetStateAsync(suspended, workspace, Cancellation);

        expired!.Status.Should().Be(HostRunStatus.Expired);
        expired.IsResting.Should().BeTrue();
        expired.Pending.Should().BeEmpty("the requests it waited for are dropped");
        expired.LastSequence.Should().Be(events.Count, "a reply after the expiry adds nothing");
        events[^1].Kind.Should().Be(HostEventKinds.RunExpired);
        Workflows.Invocations(tag, "finish").Should().Be(0);
        Fixture.Observer.For(suspended).Select(rested => rested.Status).Should().Equal(HostRunStatus.Suspended, HostRunStatus.Expired);
        (await Fixture.First.GetStateAsync(finished, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
    }

    [Fact]
    public async Task A_run_whose_replica_died__is_taken_over_from_its_last_checkpoint_without_repeating_finished_supersteps()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Slow);
        await Workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        await Fixture.KillFirstAsync(Cancellation);
        await Fixture.ElapseAsync(Fixture.LeaseDuration * 2, Cancellation);
        await Workflows.WaitUntilSlowStartedAsync(tag, Cancellation).WaitAsync(_patience, Cancellation);
        Workflows.Release(tag);
        var events = await UntilRestAsync(Fixture.Second, run, workspace);

        (await Fixture.Second.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
        Workflows.Invocations(tag, "start").Should().Be(1, "the superstep before the checkpoint is not repeated");
        Workflows.Invocations(tag, "slow").Should().Be(2, "the superstep the replica died in runs again");
        Workflows.Invocations(tag, "finish").Should().Be(1);
        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(number => (long)number));
        events.Select(hostEvent => hostEvent.Kind).Should().Contain(HostEventKinds.RunResumed);
        Outputs(events).Should().ContainSingle();
    }

    [Fact]
    public async Task Two_replicas__never_execute_one_run()
    {
        var workspace = WorkspaceId.New();
        var runs = new List<(RunId Run, string Tag)>();
        for (var index = 0; index < 8; index++)
        {
            var (run, _, tag) = await StartAsync(index % 2 == 0 ? Fixture.First : Fixture.Second, KitWorkflows.Linear, HostStartMode.Detached, workspace: workspace);
            runs.Add((run, tag));
        }

        foreach (var (run, tag) in runs)
        {
            var events = await UntilRestAsync(Fixture.Second, run, workspace);

            Outputs(events).Should().ContainSingle();
            events.Count(hostEvent => hostEvent.Kind == HostEventKinds.RunStarted).Should().Be(1);
            foreach (var executor in new[] { "start", "middle", "finish" })
            {
                Workflows.Invocations(tag, executor).Should().Be(1, $"{executor} of one run executes once");
            }
        }
    }

    [Fact]
    public async Task A_second_start_with_the_same_run_id__is_ignored()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Linear, value: 10);
        var other = Unique("second-start");

        await Fixture.Second.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Branch), KitWorkflows.Input(other, 4), HostStartMode.Detached), Cancellation);
        var events = await UntilRestAsync(Fixture.First, run, workspace);

        events.Count(hostEvent => hostEvent.Kind == HostEventKinds.RunStarted).Should().Be(1);
        Outputs(events).Single().GetProperty("value").GetInt32().Should().Be(12);
        Workflows.Invocations(other, "start").Should().Be(0);
        Workflows.Invocations(tag, "start").Should().Be(1);
    }

    [Fact]
    public async Task A_detached_start__is_picked_up_by_a_replica_with_the_runs_role()
    {
        var (run, workspace, _) = await StartAsync(Fixture.First, KitWorkflows.Linear, HostStartMode.Detached);

        var events = await UntilRestAsync(Fixture.First, run, workspace);

        Outputs(events).Should().ContainSingle();
        (await Fixture.First.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
    }

    [Fact]
    public async Task A_failing_executor__fails_the_run__and_the_observer_is_told_of_every_resting_state()
    {
        var (failing, workspace, _) = await StartAsync(Fixture.First, KitWorkflows.Failing);
        var (linear, _, _) = await StartAsync(Fixture.First, KitWorkflows.Linear, workspace: workspace);

        var events = await UntilRestAsync(Fixture.First, failing, workspace);
        await UntilRestAsync(Fixture.First, linear, workspace);

        (await Fixture.First.GetStateAsync(failing, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Failed);
        events.Select(hostEvent => hostEvent.Kind).Should().Contain(HostEventKinds.RunFailed);
        Outputs(events).Should().BeEmpty();
        Fixture.Observer.For(failing).Select(rested => rested.Status).Should().Equal(HostRunStatus.Failed);
        Fixture.Observer.For(linear).Select(rested => rested.Status).Should().Equal(HostRunStatus.Completed);
        Fixture.Observer.For(linear)[0].LastSequence.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task A_run_of_one_workspace__cannot_be_observed_answered_or_cancelled_from_another()
    {
        var (run, workspace, tag) = await StartAsync(Fixture.First, KitWorkflows.Request);
        await UntilRestAsync(Fixture.First, run, workspace);
        var request = (await Fixture.First.GetStateAsync(run, workspace, Cancellation))!.Pending.Single();
        var other = WorkspaceId.New();

        (await Fixture.Second.GetStateAsync(run, other, Cancellation)).Should().BeNull();
        (await UntilRestAsync(Fixture.Second, run, other)).Should().BeEmpty();
        await Fixture.Second.ReplyAsync(run, other, new HostReply(request.RequestId, KitWorkflows.Answer(tag, "intruder")), Cancellation);
        await Fixture.Second.CancelAsync(run, other, Cancellation);

        var state = await Fixture.First.GetStateAsync(run, workspace, Cancellation);
        state!.Status.Should().Be(HostRunStatus.Suspended);
        state.Pending.Should().ContainSingle();
        Workflows.Invocations(tag, "finish").Should().Be(0);
        (await Fixture.First.GetStateAsync(RunId.New(), workspace, Cancellation)).Should().BeNull();
        (await Fixture.First.CheckHealthAsync(Cancellation)).State.Should().Be(PrismRag.Abstractions.Operations.HealthState.Healthy);
    }

    private static async Task<(RunId Run, WorkspaceId Workspace, string Tag)> StartAsync(IWorkflowHost host, string workflow, HostStartMode mode = HostStartMode.Interactive, int value = 1, WorkspaceId? workspace = null)
    {
        var run = RunId.New();
        var owner = workspace ?? WorkspaceId.New();
        var tag = Unique(workflow);
        await host.StartAsync(new HostStartRequest(run, owner, KitWorkflows.Ref(workflow), KitWorkflows.Input(tag, value), mode), Cancellation);
        return (run, owner, tag);
    }

    // Every event of the run after the sequence, until the run rests.
    private static async Task<List<HostEvent>> UntilRestAsync(IWorkflowHost host, RunId run, WorkspaceId workspace, long after = 0)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        patience.CancelAfter(_patience);
        var events = new List<HostEvent>();
        await foreach (var hostEvent in host.ObserveAsync(run, workspace, after, patience.Token))
        {
            events.Add(hostEvent);
        }

        return events;
    }

    // What the platform waits for before anyone can reply: it shows a run as suspended once the observer of runs has
    // been told. A reply that came sooner could resume the run before the host told the observer of the rest, which it
    // then no longer reports, as the run has moved past it.
    private async Task UntilToldAsync(RunId run, HostRunStatus status)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        patience.CancelAfter(_patience);
        await Fixture.Observer.UntilToldAsync(run, status, patience.Token);
    }

    private static List<JsonElement> Outputs(IEnumerable<HostEvent> events) => [.. events.Where(hostEvent => hostEvent.Kind == HostEventKinds.RunOutput).Select(hostEvent => hostEvent.Payload)];
}
