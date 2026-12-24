using AwesomeAssertions;
using Prism.Agents.Approvals;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Xunit;

namespace Prism.Agents.Conformance.Hosting;

/// <summary><c>TCK-RUNHOST</c> (design 08, section 8; STA-10): a run host, driven by a scripted stepper so that only the host is tested. Start:
/// the run identifier is the idempotency key. Stepping: <c>Continue</c> is followed by an advance with its cursor, <c>Finished</c> by none,
/// <c>Suspend</c> by none until resumed, and a step that throws is advanced again with the same cursor. Events: gap-free sequences from 1,
/// stored before they are delivered, readable from a sequence and by a late reader; deltas delivered and not stored. Parking: the state lists
/// the requests, an answer resumes the step with the answers, a second answer changes nothing, an answer to a run that does not wait is
/// refused. Cancel and suspend, while running and while parked. Tenancy: another tenant's run does not exist. The cases of a durable host are
/// skipped, with the reason, for a host that does not declare it, and such a host's descriptor says so: a durable host resumes a run on a second instance after the first stops, and a parked run through a second instance. Lifecycle: each event reaches a handler with its identifier, and a handler that fails is retried.</summary>
/// <typeparam name="TFixture">The host's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class RunHostConformanceTests<TFixture>(TFixture fixture)
    where TFixture : IRunHostFixture
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>The host's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    /// <summary>Two tenants of this case, apart from every other case's.</summary>
    protected TwoTenantFixture Tenants { get; } = new("tck-host");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A started run is advanced with each cursor that <c>Continue</c> returns until it finishes.</summary>
    [Fact]
    public async Task Start_runs_the_stepper_to_the_end()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());

        var start = await host.Host.StartAsync(Start(run), Ct);

        start.Duplicate.Should().BeFalse();
        start.HostReference.Should().NotBeNullOrWhiteSpace();
        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal([0, 1, 2], "each Continue is followed by an advance with the cursor it returned, and Finished by none");
    }

    /// <summary>A second start with the same run returns the first, and advances nothing; two at once start one run.</summary>
    [Fact]
    public async Task A_second_start_with_the_same_run_is_a_duplicate_and_concurrent_starts_start_one_run()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var release = new TaskCompletionSource();
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Finish());

        var starts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => host.Host.StartAsync(Start(run), Ct).AsTask()));
        var again = await host.Host.StartAsync(Start(run), Ct);
        release.TrySetResult();
        await EndedAsync(host.Host, run);

        starts.Count(s => !s.Duplicate).Should().Be(1, "the run identifier is the idempotency key");
        again.Duplicate.Should().BeTrue();
        starts.Select(s => s.HostReference).Append(again.HostReference).Distinct().Should().ContainSingle();
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal(0, 1);
    }

    /// <summary>A step that returns <c>Finished</c> with a failure is final: the host does not advance it again (STA-15).</summary>
    [Fact]
    public async Task A_run_that_finished_with_a_failure_is_not_advanced_again()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Finish(RunStatus.Failed, RunEndReason.ModelFailed));

        await host.Host.StartAsync(Start(run), Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Failed);
        stepper.Advances(run.Run).Should().ContainSingle();
    }

    /// <summary>A step that throws, as a failure of the host, is advanced again with the same cursor.</summary>
    [Fact]
    public async Task A_step_that_throws_is_advanced_again_with_the_same_cursor()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Throw(new InvalidOperationException("the store could not be reached")), ScriptedAdvance.Finish());

        await host.Host.StartAsync(Start(run), Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal(0, 1, 1);
    }

    /// <summary>A step that returns <c>Suspend</c> is followed by no advance until the run is resumed, and then by one with the same cursor.</summary>
    [Fact]
    public async Task A_suspended_run_is_advanced_again_with_the_same_cursor_only_when_resumed()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Suspend(), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);

        await StateAsync(host.Host, run, s => s.Status == RunStatus.Suspended);
        await Task.Delay(50, Ct);
        stepper.Advances(run.Run).Should().HaveCount(2, "a suspended run is not advanced");
        await host.Host.ResumeAsync(run.Tenant, run.Run, "tenant reinstated", Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal(0, 1, 1);
    }

    /// <summary>Stored events have gap-free sequences from 1; a delta is delivered live and not stored.</summary>
    [Fact]
    public async Task Events_are_sequenced_from_one_without_gaps_and_deltas_are_delivered_but_not_stored()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var release = new TaskCompletionSource();
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 1, Ct).WaitAsync(Patience, Ct);

        var live = ReadAllAsync(host.Host, run, 0, follow: true);
        release.TrySetResult();
        var followed = await live;
        var stored = await ReadAllAsync(host.Host, run, 0, follow: false);

        followed.Where(e => e.Sequence > 0).Select(e => e.Sequence).Should().Equal(stored.Select(e => e.Sequence));
        stored.Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, stored.Count).Select(i => (long)i), "a stored event has the next sequence of its run");
        stored.Should().OnlyContain(e => !e.Event.IsTransient && e.Event.Sequence == e.Sequence && e.Event.Id == $"{run.Run}:{e.Sequence}");
        followed.Where(e => e.Event is ContentDeltaEvent).Should().NotBeEmpty("the deltas of the steps after the reader joined are delivered").And.OnlyContain(e => e.Sequence == 0);
        stored.Select(e => e.Event.Type).Should().Contain(["run.started", "step.started", "step.completed", "run.completed"]);
    }

    /// <summary>A reader that joins late replays what is stored, then follows; another reads from a sequence.</summary>
    [Fact]
    public async Task A_late_reader_replays_then_follows_and_a_reader_may_start_after_a_sequence()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var release = new TaskCompletionSource();
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Hold(release), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 2, Ct).WaitAsync(Patience, Ct);
        var before = (await host.Host.GetStateAsync(run.Tenant, run.Run, Ct))!.LastSequence;

        var late = ReadAllAsync(host.Host, run, 0, follow: true);
        var after = ReadAllAsync(host.Host, run, 2, follow: true);
        release.TrySetResult();

        var replayed = (await late).Where(e => e.Sequence > 0).ToList();
        replayed.Select(e => e.Sequence).Should().StartWith(Enumerable.Range(1, (int)before).Select(i => (long)i), "what was stored before the reader joined is replayed");
        replayed.Last().Event.Should().BeOfType<RunEndedEvent>("and what follows is followed to the end");
        (await after).Where(e => e.Sequence > 0).Select(e => e.Sequence).Should().Equal(replayed.Select(e => e.Sequence).Where(s => s > 2));
    }

    /// <summary>A parked run lists its requests; the answers resume it with them; a second answer changes nothing.</summary>
    [Fact]
    public async Task An_answer_resumes_a_waiting_run_once_with_the_answers()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Wait("r1", "r2"), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);

        var parked = await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        parked.Pending.Select(p => p.RequestId).Should().Equal("r1", "r2");
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r1"), Ct);
        await Task.Delay(50, Ct);
        stepper.Advances(run.Run).Should().ContainSingle("the run waits until every request has an answer");
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r2"), Ct);
        await EndedAsync(host.Host, run);
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r2", "someone-else"), Ct);

        var advances = stepper.Advances(run.Run);
        advances.Should().HaveCount(2, "an answer resumes the run exactly once");
        advances[1].Cursor.Step.Should().Be(0, "the step that waited is advanced again");
        advances[1].Answers.Select(a => (a.RequestId, a.AnsweredBy)).Should().Equal(("r1", "approver"), ("r2", "approver"));
    }

    /// <summary>An answer to a run that does not wait for it is refused with <c>run.not_waiting</c>.</summary>
    [Fact]
    public async Task An_answer_to_a_run_that_is_not_waiting_is_refused()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var release = new TaskCompletionSource();
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 1, Ct).WaitAsync(Patience, Ct);

        var answer = async () => await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r9"), Ct);

        (await answer.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotWaiting);
        release.TrySetResult();
        await EndedAsync(host.Host, run);
    }

    /// <summary>Cancelling a running run cancels its step and ends it; it is advanced no further.</summary>
    [Fact]
    public async Task Cancel_ends_a_running_run()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Hold(new TaskCompletionSource()), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 1, Ct).WaitAsync(Patience, Ct);

        await host.Host.CancelAsync(run.Tenant, run.Run, "the user left", Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Cancelled);
        stepper.Advances(run.Run).Should().ContainSingle();
        var again = async () => await host.Host.CancelAsync(run.Tenant, run.Run, null, Ct);
        (await again.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunAlreadyEnded);
    }

    /// <summary>Cancelling a parked run ends it without another advance.</summary>
    [Fact]
    public async Task Cancel_ends_a_waiting_run()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);

        await host.Host.CancelAsync(run.Tenant, run.Run, null, Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Cancelled);
        stepper.Advances(run.Run).Should().ContainSingle();
    }

    /// <summary>Suspending a running run lets its step finish, then holds it; resuming it advances the next step.</summary>
    [Fact]
    public async Task A_suspended_run_finishes_its_step_and_waits_until_resumed()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var release = new TaskCompletionSource();
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Hold(release), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 1, Ct).WaitAsync(Patience, Ct);

        await host.Host.SuspendAsync(run.Tenant, run.Run, "operator", Ct);
        release.TrySetResult();
        await StateAsync(host.Host, run, s => s.Status == RunStatus.Suspended);
        await Task.Delay(50, Ct);
        stepper.Advances(run.Run).Should().ContainSingle("the step in flight finished, and no other started");
        await host.Host.ResumeAsync(run.Tenant, run.Run, null, Ct);

        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal(0, 1);
        var resume = async () => await host.Host.ResumeAsync(run.Tenant, run.Run, null, Ct);
        (await resume.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotSuspended);
    }

    /// <summary>A run cannot be read, answered, cancelled, suspended or erased under another tenant: to the host it does not exist (TEN-3).</summary>
    [Fact]
    public async Task Another_tenants_run_does_not_exist()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var other = Tenants.Second;

        (await host.Host.GetStateAsync(other, run.Run, Ct)).Should().BeNull();
        (await ReadAllAsync(host.Host, run with { Tenant = other }, 0, follow: false)).Should().BeEmpty();
        foreach (var act in new Func<Task>[]
                 {
                     async () => await host.Host.AnswerAsync(other, run.Run, Answer("r1"), Ct),
                     async () => await host.Host.CancelAsync(other, run.Run, null, Ct),
                     async () => await host.Host.SuspendAsync(other, run.Run, null, Ct),
                     async () => await host.Host.ResumeAsync(other, run.Run, null, Ct),
                 })
        {
            (await act.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
        }

        await host.Host.EraseAsync(other, run.Run, Ct);
        await host.Host.EraseTenantAsync(other, Ct);
        (await host.Host.GetStateAsync(run.Tenant, run.Run, Ct))!.Status.Should().Be(RunStatus.WaitingForApproval, "nothing of the run's own tenant changed");
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r1"), Ct);
        (await EndedAsync(host.Host, run)).Status.Should().Be(RunStatus.Completed);
    }

    /// <summary>A host says whether it is durable; one that is not has no second instance, and the durable cases are skipped for it.</summary>
    [Fact]
    public async Task A_host_says_whether_it_is_durable()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var second = await host.StartSecondInstanceAsync(new ScriptedRunStepper(), Ct);
        if (!host.Host.Descriptor.Durable)
        {
            second.Should().BeNull("a host that is not durable has no second instance over the same stores");
            return;
        }

        second.Should().NotBeNull();
    }

    /// <summary>Durable hosts only: a run whose instance stops resumes on the second instance from its last checkpoint, and its committed steps
    /// are not advanced again.</summary>
    [Fact]
    public async Task A_run_whose_instance_stops_resumes_on_the_second_instance()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        if (!host.Host.Descriptor.Durable)
        {
            Skip("the host is not durable (RunHostDescriptor.Durable is false)");
        }

        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Hold(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)),
            ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await stepper.WaitForAdvancesAsync(run.Run, 2, Ct).WaitAsync(Patience, Ct);
        var second = (await host.StartSecondInstanceAsync(stepper, Ct))!;
        var first = stepper.Advances(run.Run)[0].HostInstance;

        await host.DisposeAsync();

        (await EndedAsync(second, run)).Status.Should().Be(RunStatus.Completed);
        var advances = stepper.Advances(run.Run);
        advances.Count(a => a.Cursor.Step == 0).Should().Be(1, "a committed step is not advanced again");
        advances[^1].Cursor.Step.Should().Be(1, "the step in flight when the instance stopped is advanced again, from the last checkpoint");
        advances[^1].HostInstance.Should().NotBe(first, "the second instance resumed the run");
    }

    /// <summary>Durable hosts only: a parked run is answered through the second instance, and resumes; it holds nothing while it waits.</summary>
    [Fact]
    public async Task A_parked_run_resumes_through_the_second_instance()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        if (!host.Host.Descriptor.Durable)
        {
            Skip("the host is not durable (RunHostDescriptor.Durable is false)");
        }

        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var second = (await host.StartSecondInstanceAsync(stepper, Ct))!;

        (await StateAsync(second, run, s => s.Status == RunStatus.WaitingForApproval)).Pending.Select(p => p.RequestId).Should().Equal("r1");
        await second.AnswerAsync(run.Tenant, run.Run, Answer("r1"), Ct);

        (await EndedAsync(second, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run.Run).Select(a => a.Cursor.Step).Should().Equal(0, 0);
        stepper.Advances(run.Run)[^1].Answers.Select(a => a.RequestId).Should().Equal("r1");
    }

    /// <summary>Each lifecycle event reaches a handler at least once, in order, with the event's identifier; a handler that throws is retried and
    /// does not stop the run (STA-8).</summary>
    [Fact]
    public async Task Each_lifecycle_event_reaches_a_handler_with_its_identifier()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        var lifecycle = host.Lifecycle;
        if (lifecycle is null)
        {
            Skip("the fixture records no lifecycle events");
            return;
        }

        lifecycle.FailNext(1);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("r1"), Ct);
        await EndedAsync(host.Host, run);
        var stored = await ReadAllAsync(host.Host, run, 0, follow: false);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        while (!lifecycle.Received.Any(e => e.Run == run.Run && e.Kind == RunLifecycleKind.Completed))
        {
            await Task.Delay(5, patience.Token);
        }

        var received = lifecycle.Received.Where(e => e.Run == run.Run).ToList();
        received.Select(e => e.Kind).Distinct().Should().Equal(RunLifecycleKind.Started, RunLifecycleKind.ApprovalRequested, RunLifecycleKind.ApprovalDecided, RunLifecycleKind.Completed);
        received.Should().OnlyContain(e => e.Tenant == run.Tenant && stored.Any(s => s.Event.Id == e.DeliveryId && s.Event.Type == e.Event.Type),
            "each delivery carries the identifier of the stored event it comes from");
        received.GroupBy(e => e.DeliveryId).Should().OnlyContain(g => g.Select(e => e.Kind).Distinct().Count() == 1, "a repeat carries the same identifier");
    }

    /// <summary>Erasing a run leaves nothing of it in the host.</summary>
    [Fact]
    public async Task Erase_leaves_nothing_of_the_run_in_the_host()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        if (!host.Host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.Erase))
        {
            Skip("the host does not declare Erase");
        }

        var run = await AdmitAsync(host, stepper, ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await EndedAsync(host.Host, run);

        await host.Host.EraseAsync(run.Tenant, run.Run, Ct);

        (await host.Host.GetStateAsync(run.Tenant, run.Run, Ct)).Should().BeNull();
        (await ReadAllAsync(host.Host, run, 0, follow: false)).Should().BeEmpty();
    }

    /// <summary>The approver rules, for a host that enforces them (WP-4.7, WP-4.8, WP-4.11; design 08, sections 4.3, 4.4 and 4.7): only an
    /// assignee decides, by name with or without <c>user:</c>, or by a group the decider holds; a refusal is <c>approval.decision_refused</c> and
    /// changes nothing; and the step resumes when every request of it is decided, with each decision and the comment of a rejection.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Only_an_assignee_decides_and_a_refused_decision_changes_nothing()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        RequireApproverRules(host.Host);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.WaitFor(Approval("a1", new ApproverRules { Assignees = ["user:lead"] }),
            Approval("a2", new ApproverRules { Assignees = ["group:leads"] })), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);

        var outsider = async () => await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("a1", "mallory") with { DeciderGroups = ["leads"] }, Ct);
        var noGroup = async () => await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("a2", "mallory") with { DeciderGroups = ["marketing"] }, Ct);
        (await outsider.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await noGroup.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await StateAsync(host.Host, run, _ => true)).Pending.Select(p => p.RequestId).Should().Equal(["a1", "a2"], "a refused decision changes nothing");

        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("a1", "lead") with { DeciderGroups = [] }, Ct);
        await host.Host.AnswerAsync(run.Tenant, run.Run, new RequestAnswer("a2", ApprovalOutcome.Reject("carol", "Not this one."), null, "carol", TimeProvider.System.GetUtcNow())
        {
            DeciderGroups = ["leads"],
        }, Ct);
        await EndedAsync(host.Host, run);

        var answers = stepper.Advances(run.Run)[1].Answers;
        answers.Select(a => (a.RequestId, a.Approval!.Decision)).Should().Equal(("a1", ApprovalDecision.Approved), ("a2", ApprovalDecision.Rejected));
        answers[1].Approval!.Reason.Should().Be("Not this one.");
    }

    /// <summary>A quorum, for a host that enforces the approver rules (HIL-8): the call is approved when enough distinct approvers have approved,
    /// and the same approver counts once; one rejection rejects at once.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_quorum_counts_each_approver_once_and_one_rejection_rejects()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        RequireApproverRules(host.Host);
        var quorum = new ApproverRules { Assignees = ["a", "b", "c"], RequiredApprovers = 2 };
        var approved = await AdmitAsync(host, stepper, ScriptedAdvance.WaitFor(Approval("q1", quorum)), ScriptedAdvance.Finish());
        var rejected = await AdmitAsync(host, stepper, ScriptedAdvance.WaitFor(Approval("q2", quorum)), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(approved), Ct);
        await host.Host.StartAsync(Start(rejected), Ct);
        await StateAsync(host.Host, approved, s => s.Status == RunStatus.WaitingForApproval);
        await StateAsync(host.Host, rejected, s => s.Status == RunStatus.WaitingForApproval);

        await host.Host.AnswerAsync(approved.Tenant, approved.Run, Answer("q1", "a"), Ct);
        await host.Host.AnswerAsync(approved.Tenant, approved.Run, Answer("q1", "a"), Ct);
        await Task.Delay(100, Ct);
        stepper.Advances(approved.Run).Should().ContainSingle("the same approver cannot count twice");
        await host.Host.AnswerAsync(approved.Tenant, approved.Run, Answer("q1", "b"), Ct);
        await host.Host.AnswerAsync(rejected.Tenant, rejected.Run, Answer("q2", "a"), Ct);
        await host.Host.AnswerAsync(rejected.Tenant, rejected.Run, new RequestAnswer("q2", ApprovalOutcome.Reject("c", "No."), null, "c", TimeProvider.System.GetUtcNow()), Ct);
        await EndedAsync(host.Host, approved);
        await EndedAsync(host.Host, rejected);

        var decision = stepper.Advances(approved.Run)[1].Answers.Single().Approval!;
        decision.Decision.Should().Be(ApprovalDecision.Approved);
        decision.DecidedBy.Split(',').Should().BeEquivalentTo(["a", "b"], "the decision names the approvers of its quorum");
        stepper.Advances(rejected.Run)[1].Answers.Single().Approval!.Decision.Should().Be(ApprovalDecision.Rejected, "one rejection rejects");
    }

    /// <summary>An edit of the arguments, for a host that enforces the approver rules: refused where the rule allows none, and the request still
    /// waits.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task An_edit_is_refused_where_the_rule_allows_none()
    {
        var stepper = new ScriptedRunStepper();
        await using var host = await Fixture.StartAsync(stepper, Ct);
        RequireApproverRules(host.Host);
        var run = await AdmitAsync(host, stepper, ScriptedAdvance.WaitFor(Approval("e1", new ApproverRules { Assignees = ["lead"] })), ScriptedAdvance.Finish());
        await host.Host.StartAsync(Start(run), Ct);
        await StateAsync(host.Host, run, s => s.Status == RunStatus.WaitingForApproval);

        var edit = async () => await host.Host.AnswerAsync(run.Tenant, run.Run,
            new RequestAnswer("e1", ApprovalOutcome.ApproveWithEdit("lead", System.Text.Json.JsonElement.Parse("""{"amount":1}""")), null, "lead", TimeProvider.System.GetUtcNow()), Ct);

        (await edit.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await StateAsync(host.Host, run, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval);
        await host.Host.AnswerAsync(run.Tenant, run.Run, Answer("e1", "lead"), Ct);
        await EndedAsync(host.Host, run);
    }

    /// <summary>A request with its terms (design 08, section 4.1), for the cases of the approver rules.</summary>
    /// <param name="id">The request's identifier.</param>
    /// <param name="rules">Who may decide, and how.</param>
    /// <returns>The request.</returns>
    protected static PendingRequest Approval(string id, ApproverRules rules) => new(id, PendingRequestKind.Approval)
    {
        CallId = id,
        Tool = "scripted_tool",
        Approval = new ApprovalTerms
        {
            Subject = "tool:scripted_tool",
            Rule = "agent:0",
            Approvers = rules,
            ExpiresAt = TimeProvider.System.GetUtcNow().AddHours(1),
            Reason = "The suite asks.",
        },
    };

    private static void RequireApproverRules(IRunHost host)
    {
        if (!host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.ApproverRules))
        {
            Skip("the host does not declare ApproverRules");
        }
    }

    /// <summary>Skips a case, with the reason.</summary>
    /// <param name="reason">Why.</param>
    protected static void Skip(string reason) => throw new InvalidOperationException(DynamicSkip + reason);

    // xUnit v3 reports a test whose exception message starts with this token as skipped, with the rest as the reason.
    private const string DynamicSkip = "$XunitDynamicSkip$";

    private async Task<RunRef> AdmitAsync(IRunHostUnderTest host, ScriptedRunStepper stepper, params ScriptedAdvance[] script)
    {
        var run = new RunRef(Tenants.First, new RunId(Guid.NewGuid().ToString("N")));
        stepper.Script(run.Run, script);
        await host.AdmitAsync(run.Tenant, run.Run, Ct);
        return run;
    }

    private static RunHostStartRequest Start(RunRef run) => new(run.Run, run.Tenant, "scripted", "1", "tck", RunStartMode.Interactive, null);

    private static RequestAnswer Answer(string request, string by = "approver") => new(request, ApprovalOutcome.Approve(by), null, by, TimeProvider.System.GetUtcNow());

    private static async Task<RunHostState> StateAsync(IRunHost host, RunRef run, Func<RunHostState, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        while (true)
        {
            if (await host.GetStateAsync(run.Tenant, run.Run, patience.Token) is { } state && until(state))
            {
                return state;
            }

            await Task.Delay(5, patience.Token);
        }
    }

    private static Task<RunHostState> EndedAsync(IRunHost host, RunRef run) =>
        StateAsync(host, run, s => s.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled);

    private static async Task<List<RunHostEvent>> ReadAllAsync(IRunHost host, RunRef run, long after, bool follow)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        var events = new List<RunHostEvent>();
        await foreach (var e in host.ReadEventsAsync(run.Tenant, run.Run, after, follow, patience.Token))
        {
            events.Add(e);
        }

        return events;
    }

    private sealed record RunRef(TenantId Tenant, RunId Run);
}
