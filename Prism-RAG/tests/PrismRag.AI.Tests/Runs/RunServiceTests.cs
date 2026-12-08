using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.AI.Runs.InProcess;
using PrismRag.AI.Tests.Canvas;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;
using static PrismRag.AI.Tests.Runs.RunsTesting;

namespace PrismRag.AI.Tests.Runs;

/// <summary>
/// A pipeline node that waits, before it finishes, until the test releases the tag its configuration names; it tells
/// the test when it has begun. It stands for a long stage.
/// </summary>
internal sealed class GateNodeFactory(string typeId, StubLog log) : IWorkflowNodeFactory
{
    private static readonly ConcurrentDictionary<string, (TaskCompletionSource Entered, TaskCompletionSource Released)> _gates = new();

    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = NodeCategory.Ingestion,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
    };

    public static Task EnteredAsync(string tag) => Gate(tag).Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

    public static void Release(string tag) => Gate(tag).Released.TrySetResult();

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new GateExecutor(context.ExecutorId, node, log);

    private static (TaskCompletionSource Entered, TaskCompletionSource Released) Gate(string tag) =>
        _gates.GetOrAdd(tag, _ => (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)));

    private sealed class GateExecutor(string executorId, NodeDefinition node, StubLog log) : NodeExecutor(executorId, node.Id)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var gate = Gate(node.Config.GetProperty("tag").GetString()!);
            log.Calls.Enqueue(node.Id);
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            log.Calls.Enqueue(node.Id + ":released");
            return NodeResult.Default;
        }
    }
}

/// <summary>The pipeline definitions of a test, by id.</summary>
internal sealed class TestDefinitions : IRunDefinitionSource
{
    private readonly ConcurrentDictionary<string, CanvasDocument> _documents = new(StringComparer.Ordinal);

    public RunKind Kind => RunKind.Pipeline;

    public WorkflowRef Add(string id, CanvasDocument document)
    {
        _documents[id] = document;
        return new WorkflowRef(id, CanvasSerializer.DefinitionHash(document), RunKind.Pipeline);
    }

    public ValueTask<CanvasDocument?> FindAsync(WorkflowRef workflow, WorkspaceId workspace, CancellationToken cancellationToken) =>
        new(_documents.GetValueOrDefault(workflow.DefinitionId));
}

/// <summary>A replica with the run service over the built-in host, stub pipeline nodes and a gate node.</summary>
internal sealed class ServiceHarness : IAsyncDisposable
{
    private ServiceHarness(RunsReplica replica, StubLog log, TestDefinitions definitions)
    {
        Replica = replica;
        Log = log;
        Definitions = definitions;
    }

    public RunsReplica Replica { get; }

    public StubLog Log { get; }

    public TestDefinitions Definitions { get; }

    public IWorkflowRunService Runs => Replica.Runs;

    public string Database => Replica.Database;

    public static async Task<ServiceHarness> CreateAsync()
    {
        var log = new StubLog();
        var definitions = new TestDefinitions();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var replica = await RunsReplica.StartAsync(database, clock, "service", new ReplicaOptions
        {
            Configure = services =>
            {
                foreach (var factory in Stubs.Catalog(log).Factories.Where(factory => factory.Descriptor.TypeId != PipelineNodeTypes.Transformer))
                {
                    services.AddSingleton(factory);
                }

                services.AddSingleton<IWorkflowNodeFactory>(new GateNodeFactory(PipelineNodeTypes.Transformer, log));
                services.AddSingleton<IRunDefinitionSource>(definitions);
            },
        });
        return new ServiceHarness(replica, log, definitions);
    }

    /// <summary>A linear pipeline whose parser has the configuration given.</summary>
    public RunRequest Linear(WorkspaceId workspace, string parserConfig = "{}") =>
        new(workspace, Definitions.Add("linear-" + parserConfig.GetHashCode(StringComparison.Ordinal), Stubs.Pipeline(
            $$"""{"id":"begin","type":"begin"},{"id":"parse","type":"parser","config":{{parserConfig}}},{"id":"chunk","type":"chunker.token"},{"id":"index","type":"indexer"}""",
            Stubs.LinearEdges)), JsonSerializer.SerializeToElement(new { document = "d1" }))
        { Trigger = "test" };

    /// <summary>A pipeline that waits at its transformer until the tag is released.</summary>
    public RunRequest Gated(WorkspaceId workspace, string tag) =>
        new(workspace, Definitions.Add("gated-" + tag, Stubs.Pipeline(
            $$$"""{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"chunk","type":"chunker.token"},{"id":"wait","type":"transformer","config":{"tag":"{{{tag}}}"}},{"id":"index","type":"indexer"}""",
            """{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"},{"from":"chunk","to":"wait"},{"from":"wait","to":"index"}""")), JsonSerializer.SerializeToElement(new { document = "d2" }));

    public Task<object?> ColumnAsync(RunId run, string column) =>
        RunsServer.ScalarAsync(Database, $"SELECT {column}::text FROM runs WHERE id = @run", ("run", run.Value));

    public Task UntilStatusAsync(RunId run, string status) =>
        Eventually.BecomesTrueAsync(async () => (string?)await ColumnAsync(run, "status") == status, $"the run becomes {status}", cancellationToken: Cancellation);

    public ValueTask DisposeAsync() => Replica.DisposeAsync();
}

[Trait("Category", "Component")]
public sealed class WorkflowRunServiceTests
{
    [Fact]
    public async Task A_start__persists_the_run_and_its_events_in_order__and_publishes_its_completion()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();

        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Linear(workspace), Cancellation)));
        var run = events[0].Run;
        await harness.UntilStatusAsync(run, "succeeded");

        events.Select(runEvent => runEvent.Type).Should().Equal(
            [RunEventTypes.RunStarted, .. Enumerable.Repeat(new[] { RunEventTypes.NodeStarted, RunEventTypes.NodeCompleted }, 4).SelectMany(pair => pair), RunEventTypes.RunCompleted]);
        events.Where(runEvent => runEvent.Type == RunEventTypes.NodeStarted).Select(runEvent => runEvent.NodeId).Should().Equal("begin", "parse", "chunk", "index");
        events.Select(runEvent => runEvent.Sequence).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        events[^1].Data.GetProperty("outputs").GetArrayLength().Should().Be(0);
        (await harness.ColumnAsync(run, "step_count")).Should().Be("4");
        (await harness.ColumnAsync(run, "outputs")).Should().Be("[]");
        (await harness.ColumnAsync(run, "trigger")).Should().Be("test");
        (await harness.ColumnAsync(run, "finished_at")).Should().NotBeNull();
        (await RunsServer.CountAsync(harness.Database, $"SELECT count(*) FROM {PlatformTables.OutboxTable} WHERE type = @type", ("type", RunCompleted.EventType))).Should().Be(1);
        harness.Log.Calls.Should().Equal("begin", "parse", "chunk", "index");
    }

    [Fact]
    public async Task An_observer_joining_late__replays_then_follows()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var tag = "late-" + RunId.New();
        var run = await InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Gated(workspace, tag), Cancellation));
        await GateNodeFactory.EnteredAsync(tag);
        (await harness.ColumnAsync(run, "status")).Should().Be("queued", "the row is the service's until the run rests");

        var following = InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));
        GateNodeFactory.Release(tag);
        var events = await following;
        var tail = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, events[^2].Sequence, Cancellation)));
        var none = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, events[^1].Sequence, Cancellation)));

        events[0].Type.Should().Be(RunEventTypes.RunStarted);
        events[^1].Type.Should().Be(RunEventTypes.RunCompleted);
        events.Where(runEvent => runEvent.Type == RunEventTypes.NodeCompleted).Select(runEvent => runEvent.NodeId).Should().Equal("begin", "parse", "chunk", "wait", "index");
        tail.Select(runEvent => runEvent.Type).Should().Equal(RunEventTypes.RunCompleted);
        none.Should().BeEmpty("a client that saw the end gets nothing more");
        await harness.UntilStatusAsync(run, "succeeded");
    }

    [Fact]
    public async Task A_cancel__stops_the_execution_and_marks_the_run_cancelled()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var tag = "cancel-" + RunId.New();
        var run = await InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Gated(workspace, tag), Cancellation));
        await GateNodeFactory.EnteredAsync(tag);

        await InAsync(workspace, async () =>
        {
            await harness.Runs.CancelAsync(run, Cancellation);
            return 0;
        });
        var events = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));
        await harness.UntilStatusAsync(run, "cancelled");

        events[^1].Type.Should().Be(RunEventTypes.RunCancelled);
        events.Should().NotContain(runEvent => runEvent.Type == RunEventTypes.RunCompleted);
        harness.Log.Calls.Should().NotContain("index").And.NotContain("wait:released");
        (await RunsServer.CountAsync(harness.Database, $"SELECT count(*) FROM {PlatformTables.OutboxTable} WHERE type = @type", ("type", RunCompleted.EventType))).Should().Be(1);
    }

    [Fact]
    public async Task A_failure__marks_the_run_failed_with_a_problem()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();

        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Linear(workspace, """{"fail":true}"""), Cancellation)));
        var run = events[0].Run;
        await harness.UntilStatusAsync(run, "failed");
        var error = JsonDocument.Parse((string)(await harness.ColumnAsync(run, "error"))!).RootElement;

        events.Should().Contain(runEvent => runEvent.Type == RunEventTypes.NodeFailed && runEvent.NodeId == "parse");
        events[^1].Type.Should().Be(RunEventTypes.RunFailed);
        error.GetProperty("code").GetString().Should().Be(RunLimits.NodeFailedCode);
        error.GetProperty("detail").GetString().Should().Contain("told to fail");
        harness.Log.Calls.Should().NotContain("chunk");
    }

    [Fact]
    public async Task Events__are_stored_before_they_are_delivered__so_a_failed_delivery_loses_none()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var tag = "delivery-" + RunId.New();
        var run = await InAsync(workspace, () => harness.Runs.StartDetachedAsync(harness.Gated(workspace, tag), Cancellation));
        await GateNodeFactory.EnteredAsync(tag);

        var delivered = new List<RunEvent>();
        var failing = async () => await InAsync(workspace, async () =>
        {
            await foreach (var runEvent in harness.Runs.ObserveAsync(run, 0, Cancellation))
            {
                delivered.Add(runEvent);
                throw new IOException("The client went away.");
            }

            return 0;
        });
        await failing.Should().ThrowAsync<IOException>();
        GateNodeFactory.Release(tag);
        var all = await InAsync(workspace, () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));

        delivered.Should().ContainSingle();
        all[0].Should().BeEquivalentTo(delivered[0], options => options.ComparingByMembers<JsonElement>().Excluding(runEvent => runEvent.Data));
        all[^1].Type.Should().Be(RunEventTypes.RunCompleted);
        all.Count(runEvent => runEvent.Type == RunEventTypes.NodeCompleted).Should().Be(5);
    }

    [Fact]
    public async Task A_run__is_its_workspaces_only__and_needs_a_scope()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(harness.Linear(workspace), Cancellation)));
        var run = events[0].Run;

        var elsewhere = await InAsync(WorkspaceId.New(), () => AllAsync(harness.Runs.ObserveAsync(run, 0, Cancellation)));
        var resumed = await InAsync(workspace, () => AllAsync(harness.Runs.ResumeAsync(run, new ExternalReply("none", JsonSerializer.SerializeToElement(new { })), Cancellation)));
        var unscoped = () => harness.Runs.CancelAsync(run, Cancellation);
        var crossing = () => InAsync(WorkspaceId.New(), () => harness.Runs.StartDetachedAsync(harness.Linear(workspace), Cancellation));

        elsewhere.Should().BeEmpty();
        resumed.Should().BeEmpty("a run that waits for nothing has nothing to resume");
        await unscoped.Should().ThrowAsync<InvalidOperationException>().WithMessage("*workspace scope*");
        await crossing.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cannot be started from workspace*");
    }

    [Fact]
    public async Task A_definition_that_changed_since_the_start__or_that_is_gone__fails_the_run()
    {
        await using var harness = await ServiceHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var request = harness.Linear(workspace);
        var changed = request with { Workflow = request.Workflow with { VersionHash = "an-older-version" } };
        var gone = request with { Workflow = request.Workflow with { DefinitionId = "gone" } };
        var agent = request with { Workflow = request.Workflow with { Kind = RunKind.Agent } };

        foreach (var (failing, expected) in new[] { (changed, "now"), (gone, "no definition"), (agent, "No definition source") })
        {
            var events = await InAsync(workspace, () => AllAsync(harness.Runs.StartAsync(failing, Cancellation)));

            events[^1].Type.Should().Be(RunEventTypes.RunFailed);
            events[^1].Data.GetProperty("detail").GetString().Should().Contain(expected);
        }
    }
}

[Trait("Category", "Component")]
public sealed class RunEventStoreTests
{
    [Fact]
    public async Task Sequences__are_gap_free_under_concurrent_appends__and_a_read_after_one_returns_only_later_events()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var at = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

        var (all, later) = await InAsync(workspace, async () =>
        {
            await Task.WhenAll(Enumerable.Range(0, 40).Select(async index =>
            {
                await using var scope = harness.Replica.Provider.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
                await RunEventStore.AppendAsync(context, run, workspace, new HostEventData(HostEventKinds.Custom, $"executor-{index}", HostEventMapping.Empty), holder: null, at, Cancellation);
            }));

            await using var scope = harness.Replica.Provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
            return (await RunEventStore.ReadAsync(context, run, 0, Cancellation), await RunEventStore.ReadAsync(context, run, 30, Cancellation));
        });

        all.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, 40).Select(number => (long)number));
        all.Select(hostEvent => hostEvent.ExecutorId).Should().OnlyHaveUniqueItems();
        later.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(31, 10).Select(number => (long)number));
    }

    [Fact]
    public async Task An_append_by_a_replica_that_does_not_hold_the_run__is_refused()
    {
        await using var harness = await CheckpointHarness.CreateAsync();
        var workspace = WorkspaceId.New();
        var run = RunId.New();

        var appended = await InAsync(workspace, async () =>
        {
            await harness.Replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("fence"), HostStartMode.Detached), Cancellation);
            await using var scope = harness.Replica.Provider.CreateAsyncScope();
            return await RunEventStore.AppendAsync(scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>(), run, workspace, new HostEventData(HostEventKinds.Custom, null, HostEventMapping.Empty), holder: "another-replica", DateTimeOffset.UnixEpoch, Cancellation);
        });

        appended.Should().BeNull();
    }

    [Fact]
    public async Task A_live_observer_on_another_replica__is_woken_by_the_events_stored_here()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new KitWorkflows();
        void Kit(IServiceCollection services) => services.AddSingleton<IWorkflowSource>(workflows);
        await using var executing = await RunsReplica.StartAsync(database, clock, "executing", new ReplicaOptions { Configure = Kit });

        // The observing replica reads again only every half minute, so it can only be in time if it is woken.
        await using var observing = await RunsReplica.StartAsync(database, clock, "observing", new ReplicaOptions { Configure = Kit, RunsRole = false, PollInterval = TimeSpan.FromSeconds(30) });
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "live-" + run;
        await executing.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Slow), KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        var following = AllAsync(observing.Host.ObserveAsync(run, workspace, 0, Cancellation), TimeSpan.FromSeconds(20));
        await Task.Delay(TimeSpan.FromMilliseconds(300), Cancellation);
        workflows.Release(tag);
        var events = await following;
        var stored = await AllAsync(executing.Host.ObserveAsync(run, workspace, 0, Cancellation));

        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(stored.Select(hostEvent => hostEvent.Sequence));
        events.Should().Contain(hostEvent => hostEvent.Kind == HostEventKinds.RunOutput);
    }
}

[Trait("Category", "Integration")]
public sealed class RunRecoveryTests
{
    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_run_abandoned_midway__is_resumed_and_completes__without_repeating_finished_nodes()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new KitWorkflows();
        void Kit(IServiceCollection services) => services.AddSingleton<IWorkflowSource>(workflows);
        var dying = await RunsReplica.StartAsync(database, clock, "dying", new ReplicaOptions { Configure = Kit, LeaseDuration = _lease });
        await using var surviving = await RunsReplica.StartAsync(database, clock, "surviving", new ReplicaOptions { Configure = Kit, LeaseDuration = _lease });
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "abandoned-" + run;
        await dying.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Slow), KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        await dying.KillAsync();
        clock.Advance(_lease * 2);
        await Eventually.BecomesTrueAsync(() => workflows.Invocations(tag, "slow") == 2, "the surviving replica runs the slow superstep again", cancellationToken: Cancellation);
        workflows.Release(tag);
        var events = await AllAsync(surviving.Host.ObserveAsync(run, workspace, 0, Cancellation));
        await dying.DisposeAsync();

        (await surviving.Host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
        workflows.Invocations(tag, "start").Should().Be(1, "the superstep before the checkpoint is not repeated");
        workflows.Invocations(tag, "finish").Should().Be(1);
        events.Should().ContainSingle(hostEvent => hostEvent.Kind == HostEventKinds.RunResumed);
        events.Select(hostEvent => hostEvent.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(number => (long)number));
    }

    [Fact]
    public async Task Two_recovery_services__do_not_both_resume_one_run()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new KitWorkflows();
        void Kit(IServiceCollection services) => services.AddSingleton<IWorkflowSource>(workflows);
        var dying = await RunsReplica.StartAsync(database, clock, "dying", new ReplicaOptions { Configure = Kit, LeaseDuration = _lease });
        await using var one = await RunsReplica.StartAsync(database, clock, "one", new ReplicaOptions { Configure = Kit, LeaseDuration = _lease });
        await using var other = await RunsReplica.StartAsync(database, clock, "other", new ReplicaOptions { Configure = Kit, LeaseDuration = _lease });
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "contested-" + run;
        await dying.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Slow), KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        await dying.KillAsync();
        clock.Advance(_lease * 2);
        await Task.WhenAll(one.Host.SweepAsync(Cancellation), other.Host.SweepAsync(Cancellation));
        await Eventually.BecomesTrueAsync(() => workflows.Invocations(tag, "slow") >= 2, "a surviving replica runs the slow superstep again", cancellationToken: Cancellation);
        workflows.Release(tag);
        var events = await AllAsync(one.Host.ObserveAsync(run, workspace, 0, Cancellation));
        await dying.DisposeAsync();

        workflows.Invocations(tag, "slow").Should().Be(2, "one replica took the run over, not both");
        workflows.Invocations(tag, "finish").Should().Be(1);
        events.Should().ContainSingle(hostEvent => hostEvent.Kind == HostEventKinds.RunResumed);
    }
}

/// <summary>
/// A replica asked to stop, as a host is on scale-in (NFR-AVAIL-005; design document 07, section 9): its executions
/// stop at their last checkpoint before it is gone, none of them fails for it, and their leases are released so that
/// another replica carries them on at once (found by WP-10.4, whose removed workers failed the documents they held when
/// their embedding calls met the host's provider clients already disposed).
/// </summary>
[Trait("Category", "Integration")]
public sealed class RunHandOverTests
{
    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_replica_that_stops__hands_its_run_over_at_its_checkpoint__and_another_carries_it_to_the_end()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new HandOverWorkflows();
        void Source(IServiceCollection services) => services.AddSingleton<IWorkflowSource>(workflows);
        var stopping = await RunsReplica.StartAsync(database, clock, "stopping", new ReplicaOptions { Configure = Source, LeaseDuration = _lease });
        await using var taking = await RunsReplica.StartAsync(database, clock, "taking", new ReplicaOptions { Configure = Source, LeaseDuration = _lease });
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "handed-over-" + run;
        await stopping.Host.StartAsync(new HostStartRequest(run, workspace, HandOverWorkflows.Ref, KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.EnteredAsync(tag);

        await stopping.StopAsAHostAsync();
        var idle = stopping.Host.IdleAsync(CancellationToken.None).IsCompleted;
        await Eventually.BecomesTrueAsync(() => workflows.Invocations(tag, "call") == 2, "the other replica takes the run over without waiting for the lease to run out", cancellationToken: Cancellation);
        workflows.Release(tag);
        var events = await AllAsync(taking.Host.ObserveAsync(run, workspace, 0, Cancellation));
        await stopping.DisposeAsync();

        idle.Should().BeTrue("nothing of the run goes on in a stopped replica, whose services may be disposed now");
        (await taking.Host.GetStateAsync(run, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed);
        events.Should().NotContain(hostEvent => hostEvent.Kind == HostEventKinds.ExecutorFailed || hostEvent.Kind == HostEventKinds.RunFailed, "the call the stop interrupted failed for the stop, not for the run");
        events.Should().ContainSingle(hostEvent => hostEvent.Kind == HostEventKinds.RunResumed);
        workflows.Invocations(tag, "start").Should().Be(1, "the superstep before the checkpoint is not repeated");
        workflows.Invocations(tag, "finish").Should().Be(1);
    }

    /// <summary>
    /// start → call → finish. The call waits until the test releases its tag; cancelled, it fails as a provider call does
    /// whose client the stopping host disposed: not with a cancellation.
    /// </summary>
    private sealed class HandOverWorkflows : IWorkflowSource
    {
        private readonly ConcurrentDictionary<(string Tag, string Executor), int> _invocations = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _released = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _entered = new(StringComparer.Ordinal);

        public static WorkflowRef Ref { get; } = new("handover.call", "handover-v1", RunKind.Agent);

        public int Invocations(string tag, string executor) => _invocations.GetValueOrDefault((tag, executor));

        public void Release(string tag) => Gate(_released, tag).TrySetResult();

        public Task EnteredAsync(string tag) => Gate(_entered, tag).Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

        public ValueTask<Workflow> BuildAsync(WorkflowRef reference, RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
        {
            var start = Step("start");
            Func<JsonElement, IWorkflowContext, CancellationToken, ValueTask<JsonElement>> wait = async (message, _, token) =>
            {
                var tag = message.GetProperty("tag").GetString()!;
                Count(tag, "call");
                Gate(_entered, tag).TrySetResult();
                try
                {
                    await Gate(_released, tag).Task.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw new ObjectDisposedException("ResiliencePipeline", "This resilience pipeline has been disposed and cannot be used anymore.");
                }

                return message;
            };
            var call = wait.BindAsExecutor("call");
            var finish = Step("finish");
            return new(new WorkflowBuilder(start).AddEdge(start, call).AddEdge(call, finish).WithOutputFrom(finish).Build());
        }

        private static TaskCompletionSource Gate(ConcurrentDictionary<string, TaskCompletionSource> gates, string tag) =>
            gates.GetOrAdd(tag, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        private ExecutorBinding Step(string name)
        {
            Func<JsonElement, JsonElement> counted = message =>
            {
                Count(message.GetProperty("tag").GetString()!, name);
                return message;
            };
            return counted.BindAsExecutor(name);
        }

        private void Count(string tag, string executor) => _invocations.AddOrUpdate((tag, executor), 1, (_, count) => count + 1);
    }
}

[Trait("Category", "Component")]
public sealed class RunLimitTests
{
    [Fact]
    public async Task A_segment_that_runs_past_its_time_limit__fails_the_run_with_the_limits_code()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var workflows = new KitWorkflows();
        await using var replica = await RunsReplica.StartAsync(database, clock, "limited", new ReplicaOptions { Configure = services => services.AddSingleton<IWorkflowSource>(workflows), SegmentTimeLimit = TimeSpan.FromSeconds(10) });
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var tag = "limit-" + run;
        await replica.Host.StartAsync(new HostStartRequest(run, workspace, KitWorkflows.Ref(KitWorkflows.Slow), KitWorkflows.Input(tag), HostStartMode.Interactive), Cancellation);
        await workflows.WaitUntilSlowStartedAsync(tag, Cancellation);

        clock.Advance(TimeSpan.FromSeconds(11));
        var events = await AllAsync(replica.Host.ObserveAsync(run, workspace, 0, Cancellation));
        await Eventually.BecomesTrueAsync(async () => (string?)await RunsServer.ScalarAsync(database, "SELECT status FROM runs WHERE id = @run", ("run", run.Value)) == "failed", "the service records the failure", cancellationToken: Cancellation);
        var error = JsonDocument.Parse((string)(await RunsServer.ScalarAsync(database, "SELECT error::text FROM runs WHERE id = @run", ("run", run.Value)))!).RootElement;

        events[^1].Kind.Should().Be(HostEventKinds.RunFailed);
        events[^1].Payload.GetProperty("code").GetString().Should().Be(RunLimits.TimeLimitCode);
        error.GetProperty("code").GetString().Should().Be(RunLimits.TimeLimitCode);
        workflows.Invocations(tag, "finish").Should().Be(0);
    }
}
