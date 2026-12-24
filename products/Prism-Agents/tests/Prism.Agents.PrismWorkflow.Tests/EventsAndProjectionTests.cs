using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.3: the run's events on this host (design 08, section 3.6), against the in-process host's.</summary>
[Trait("Category", "Component")]
public sealed class RunEventSequenceTests
{
    [Fact]
    public async Task The_events_of_a_run_are_those_of_the_in_process_host()
    {
        ScriptedAdvance[] Script() => [ScriptedAdvance.Continue(), ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish()];
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, Script());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        await Runs.EndedAsync(process.Host, run);

        var services = new ServiceCollection();
        services.AddPrismAgents().Services.AddSingleton<IRunStepper>(stepper);
        await using var provider = services.BuildServiceProvider();
        var inProcess = provider.GetRequiredService<IRunHost>();
        var reference = new RunId(Guid.NewGuid().ToString("N"));
        stepper.Script(reference, Script());
        await Admission.CreateAsync(provider.GetRequiredService<IRunStore>(), Runs.Tenant, reference, "scripted", "1", Runs.Ct);
        await inProcess.StartAsync(new RunHostStartRequest(reference, Runs.Tenant, "scripted", "1", null, RunStartMode.Interactive, null), Runs.Ct);
        await Runs.StateAsync(inProcess, reference, s => s.Status == RunStatus.WaitingForApproval);
        await inProcess.AnswerAsync(Runs.Tenant, reference, Runs.Approve("r1"), Runs.Ct);
        await Runs.EndedAsync(inProcess, reference);

        var mine = (await Runs.EventsAsync(process.Host, run)).Select(e => e.Event.Type).ToList();
        var theirs = (await Runs.EventsAsync(inProcess, reference)).Select(e => e.Event.Type).ToList();
        mine.Should().Equal(theirs, "a caller sees one event model on both hosts");
    }

    [Fact]
    public async Task Sequence_numbers_stay_ordered_across_a_resume_and_a_reader_from_a_sequence_misses_nothing()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Wait("r1"), ScriptedAdvance.Continue(), ScriptedAdvance.Finish());
        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var before = await Runs.EventsAsync(process.Host, run);
        await process.StopAsync();
        var second = await rig.StartProcessAsync("b", stepper);
        await second.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        await Runs.EndedAsync(second.Host, run);

        var all = await Runs.EventsAsync(second.Host, run);
        var after = new List<RunHostEvent>();
        await foreach (var e in second.Host.ReadEventsAsync(Runs.Tenant, run, parked.LastSequence, follow: false, Runs.Ct))
        {
            after.Add(e);
        }

        all.Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, all.Count).Select(i => (long)i));
        all.Take(before.Count).Select(e => e.Event.Id).Should().Equal(before.Select(e => e.Event.Id), "what was read before the restart reads the same after it");
        after.Select(e => e.Sequence).Should().Equal(all.Where(e => e.Sequence > parked.LastSequence).Select(e => e.Sequence));
        all[^1].Event.Should().BeOfType<RunEndedEvent>();
    }
}

/// <summary>WP-4.3: the projection keeps the run record in step with the host, and never ahead of it.</summary>
[Trait("Category", "Component")]
public sealed class RunProjectionTests
{
    [Fact]
    public async Task The_run_record_reaches_the_hosts_state()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var runs = process.Services.GetRequiredService<IRunStore>();
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());

        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var record = await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.Status == RunStatus.WaitingForApproval);
        record!.ProjectedSequence.Should().BeLessThanOrEqualTo(await rig.Events.MaxSequenceAsync((await Runs.InstanceAsync(rig, run)).InstanceId, Runs.Ct),
            "the record is never ahead of the host");
        parked.Pending.Should().ContainSingle();
        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        await Runs.EndedAsync(process.Host, run);
        (await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.IsTerminal))!.Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task The_projector_run_twice_changes_nothing_and_two_projectors_do_not_double_count()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var runs = process.Services.GetRequiredService<IRunStore>();
        var projected = (await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.Status == RunStatus.WaitingForApproval))!.ProjectedSequence;
        var handler = new RecordingLifecycleHandler();
        RunProjector Projector() => Projectors.Create(process.Services, handler);

        (await Projector().ProjectAsync(Runs.Tenant, run, Runs.Ct)).Should().BeFalse("the record is where the host is");
        var results = await Task.WhenAll(Projector().ProjectAsync(Runs.Tenant, run, Runs.Ct).AsTask(), Projector().ProjectAsync(Runs.Tenant, run, Runs.Ct).AsTask());

        results.Should().AllBeEquivalentTo(false);
        (await runs.GetAsync(Runs.Tenant, run, Runs.Ct))!.ProjectedSequence.Should().Be(projected);
        handler.Received.Should().BeEmpty("nothing after projected_sequence is delivered again");
        parked.LastSequence.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task A_projector_that_stops_resumes_from_projected_sequence()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var runs = process.Services.GetRequiredService<IRunStore>();
        await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.Status == RunStatus.WaitingForApproval);
        await Task.Delay(300, Runs.Ct);
        await process.StopAsync();

        // Another process cancels the run and stores its event while no projector runs.
        var instance = await Runs.InstanceAsync(rig, run);
        using (Prism.Workflows.Abstractions.TenantScope.Begin(Runs.Tenant.Value))
        {
            await rig.Instances.UpdateAsync(instance.InstanceId, m =>
            {
                m.Status = Prism.Workflows.Abstractions.InstanceStatus.Cancelled;
                m.TerminalReason = "operator";
                m.ClearLease = true;
            }, Runs.Ct);
            await rig.Events.AppendBatchAsync([new Prism.Workflows.Abstractions.EventEnvelope
            {
                InstanceId = instance.InstanceId,
                Sequence = await rig.Events.MaxSequenceAsync(instance.InstanceId, Runs.Ct) + 1,
                EventType = Prism.Workflows.Abstractions.WorkflowEventTypes.InstanceCancelled,
                TenantId = Runs.Tenant.Value,
                PayloadJson = """{"reason":"operator"}""",
                OccurredAt = DateTimeOffset.UtcNow,
                WorkflowName = "agent.scripted",
            }], Runs.Ct);
        }

        var later = await rig.StartProcessAsync("b", stepper, o => o.Role = RunHostRole.Starter);
        var handler = new RecordingLifecycleHandler();
        var projector = Projectors.Create(later.Services, handler);
        (await projector.ProjectAsync(Runs.Tenant, run, Runs.Ct)).Should().BeTrue();

        handler.Received.Select(e => e.Kind).Should().Equal(RunLifecycleKind.Cancelled);
        handler.Received[0].DeliveryId.Should().Be($"{run}:{parked.LastSequence + 1}");
        (await later.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct))!.EndReason.Should().Be(RunEndReason.Cancelled);
    }

    [Fact]
    public async Task A_projector_reads_each_event_of_a_run_once_over_its_projections_and_delivers_what_a_fresh_one_does()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Continue(), ScriptedAdvance.Wait("r1"), ScriptedAdvance.Continue(),
            ScriptedAdvance.Finish());
        var runs = process.Services.GetRequiredService<IRunStore>();
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.Status == RunStatus.WaitingForApproval);

        // The record held at projected_sequence 0, so that this projector delivers every event whatever the process's own projector did.
        var counting = new CountingEventStore(rig.Events);
        var handler = new RecordingLifecycleHandler();
        var projector = new RunProjector(new EventStoreOverride(process.Services, counting), new LifecycleHandlerTests.FrozenRunStore(runs, projected: 0),
            process.Services.GetRequiredService<IRunEndWriter>(), [handler], TimeProvider.System);
        await projector.ProjectAsync(Runs.Tenant, run, Runs.Ct);
        var afterPark = counting.Read.Count;
        await projector.ProjectAsync(Runs.Tenant, run, Runs.Ct);
        var again = counting.Read.Count - afterPark;
        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        await Runs.EndedAsync(process.Host, run);
        await projector.ProjectAsync(Runs.Tenant, run, Runs.Ct);
        var instance = await Runs.InstanceAsync(rig, run);

        afterPark.Should().BeGreaterThan(0);
        again.Should().Be(0, "a projection with no new event reads none");
        counting.Read.Should().OnlyHaveUniqueItems("each projection reads only the events after the last one read, not the run's whole history again");
        counting.Read.Max().Should().BeLessThanOrEqualTo(await rig.Events.MaxSequenceAsync(instance.InstanceId, Runs.Ct));

        var fresh = new RecordingLifecycleHandler();
        await Projectors.Create(process.Services, fresh, new LifecycleHandlerTests.FrozenRunStore(runs, projected: 0)).ProjectAsync(Runs.Tenant, run, Runs.Ct);
        handler.Received.Select(e => (e.DeliveryId, e.Kind)).Should().Equal(fresh.Received.Select(e => (e.DeliveryId, e.Kind)),
            "a mapper kept between projections maps the later events, an approval's decision among them, as one that reads from the first event");
        handler.Received.Select(e => e.Kind).Should().Equal(RunLifecycleKind.Started, RunLifecycleKind.ApprovalRequested, RunLifecycleKind.ApprovalDecided,
            RunLifecycleKind.Completed);
    }

    // The instance's event store, counting the events it hands out by their sequence.
    private sealed class CountingEventStore(Prism.Workflows.Core.IEventStore inner) : Prism.Workflows.Core.IEventStore
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<long> _read = new();

        public IReadOnlyList<long> Read => [.. _read];

        public ValueTask AppendBatchAsync(IReadOnlyList<Prism.Workflows.Abstractions.EventEnvelope> events, CancellationToken cancellationToken) =>
            inner.AppendBatchAsync(events, cancellationToken);

        public ValueTask<Prism.Workflows.Abstractions.Page<Prism.Workflows.Abstractions.EventEnvelope>> QueryAsync(Prism.Workflows.Core.EventQuery query,
            CancellationToken cancellationToken) => inner.QueryAsync(query, cancellationToken);

        public async IAsyncEnumerable<Prism.Workflows.Abstractions.EventEnvelope> ReadAsync(string instanceId, long fromExclusive,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var e in inner.ReadAsync(instanceId, fromExclusive, cancellationToken))
            {
                _read.Enqueue(e.Sequence);
                yield return e;
            }
        }

        public ValueTask<long> MaxSequenceAsync(string instanceId, CancellationToken cancellationToken) => inner.MaxSequenceAsync(instanceId, cancellationToken);
    }

    private sealed class EventStoreOverride(IServiceProvider inner, Prism.Workflows.Core.IEventStore events) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(Prism.Workflows.Core.IEventStore) ? events : inner.GetService(serviceType);
    }
}

/// <summary>WP-4.3: lifecycle handlers (STA-8).</summary>
[Trait("Category", "Component")]
public sealed class LifecycleHandlerTests
{
    [Fact]
    public async Task Each_kind_is_delivered_once_in_order_in_the_normal_case()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var handler = new RecordingLifecycleHandler();
        var process = await rig.StartProcessAsync("a", stepper, lifecycle: handler);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Suspend(), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1"), Runs.Ct);
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.Suspended);
        await process.Host.ResumeAsync(Runs.Tenant, run, null, Runs.Ct);
        await Runs.EndedAsync(process.Host, run);

        var received = await Runs.UntilAsync(() => Task.FromResult(handler.Received.Where(e => e.Run == run).ToList()), l => l.Any(e => e.Kind == RunLifecycleKind.Completed));
        received.Select(e => e.Kind).Should().Equal(RunLifecycleKind.Started, RunLifecycleKind.ApprovalRequested, RunLifecycleKind.ApprovalDecided, RunLifecycleKind.Suspended,
            RunLifecycleKind.Resumed, RunLifecycleKind.Completed);
        received.Select(e => e.DeliveryId).Should().OnlyHaveUniqueItems();
        received.Select(e => e.Event.Sequence).Should().BeInAscendingOrder();
        received.Should().OnlyContain(e => !e.Redelivered);
    }

    [Fact]
    public async Task A_handler_that_throws_is_retried_and_does_not_stop_the_run()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var handler = new RecordingLifecycleHandler();
        handler.FailNext(2);
        var process = await rig.StartProcessAsync("a", stepper, lifecycle: handler);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Continue(), ScriptedAdvance.Finish());

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        var received = await Runs.UntilAsync(() => Task.FromResult(handler.Received.Where(e => e.Run == run).ToList()), l => l.Any(e => e.Kind == RunLifecycleKind.Completed));
        received[0].Kind.Should().Be(RunLifecycleKind.Started);
        received[0].Redelivered.Should().BeTrue("the delivery that reached the handler was its third, and says so");
    }

    [Fact]
    public async Task After_a_crash_a_kind_may_be_delivered_again_with_the_same_identifier()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        var runs = process.Services.GetRequiredService<IRunStore>();
        var handler = new RecordingLifecycleHandler();

        // A projector that delivered and stopped before it wrote the record, and the one after it: both deliver, with one identifier.
        var projected = (await Runs.UntilAsync(() => runs.GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.Status == RunStatus.WaitingForApproval))!.ProjectedSequence;
        var first = Projectors.Create(process.Services, handler, new FrozenRunStore(runs, projected: 0));
        var second = Projectors.Create(process.Services, handler, new FrozenRunStore(runs, projected: 0));
        await first.ProjectAsync(Runs.Tenant, run, Runs.Ct);
        await second.ProjectAsync(Runs.Tenant, run, Runs.Ct);

        projected.Should().BeGreaterThan(0);
        handler.Received.GroupBy(e => e.DeliveryId).Should().OnlyContain(g => g.Count() == 2);
        handler.Received.Select(e => e.Kind).Distinct().Should().Equal(RunLifecycleKind.Started, RunLifecycleKind.ApprovalRequested);
    }

    // The record as a projector saw it before a crash: its projected_sequence held back, and nothing written.
    internal sealed class FrozenRunStore(IRunStore inner, long projected) : IRunStore
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<RunAdmission> CreateAsync(Tenancy.TenantId tenant, NewRun run, CancellationToken ct) => inner.CreateAsync(tenant, run, ct);

        public async ValueTask<RunRecord?> GetAsync(Tenancy.TenantId tenant, RunId run, CancellationToken ct) =>
            await inner.GetAsync(tenant, run, ct) is { } record ? record with { ProjectedSequence = projected } : null;

        public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(Tenancy.TenantId tenant, string idempotencyKey, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(tenant, idempotencyKey, ct);

        public ValueTask<Page<RunRecord>> ListAsync(Tenancy.TenantId tenant, RunQuery query, CancellationToken ct) => inner.ListAsync(tenant, query, ct);

        public ValueTask SetHostReferenceAsync(Tenancy.TenantId tenant, RunId run, string hostReference, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<bool> ProjectAsync(Tenancy.TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) => ValueTask.FromResult(false);

        public ValueTask DeleteAsync(Tenancy.TenantId tenant, RunId run, CancellationToken ct) => ValueTask.CompletedTask;
    }
}

internal static class Projectors
{
    public static RunProjector Create(IServiceProvider services, IRunLifecycleHandler handler, IRunStore? runs = null) =>
        new(services, runs ?? services.GetRequiredService<IRunStore>(), services.GetRequiredService<IRunEndWriter>(), [handler], TimeProvider.System);
}
