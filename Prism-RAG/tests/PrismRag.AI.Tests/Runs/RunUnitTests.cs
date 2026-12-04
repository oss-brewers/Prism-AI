using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.AI.Runs.InProcess;
using PrismRag.AI.Tests.Canvas;
using PrismRag.SharedKernel.Ids;
using Run = PrismRag.AI.Runs.Run;
using RunStatus = PrismRag.AI.Runs.RunStatus;

namespace PrismRag.AI.Tests.Runs;

[Trait("Category", "Unit")]
public sealed class RunTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private static RunRequest Request(RunKind kind = RunKind.Pipeline) =>
        new(WorkspaceId.New(), new WorkflowRef("general", "hash-1", kind), JsonSerializer.SerializeToElement(new { document = "d1" })) { Trigger = "ingestion", Session = Guid.Empty };

    [Fact]
    public void A_run__is_created_running_for_an_interactive_start__and_queued_for_a_detached_one()
    {
        var request = Request();

        var interactive = Run.Create(RunId.New(), request, interactive: true, _now);
        var detached = Run.Create(RunId.New(), request, interactive: false, _now);

        interactive.Should().BeEquivalentTo(new { Status = RunStatus.Running, StartedAt = (DateTimeOffset?)_now, Kind = RunKind.Pipeline, DefinitionRef = "general", DefinitionHash = "hash-1", Trigger = "ingestion", WorkspaceId = request.Workspace }, options => options.ExcludingMissingMembers());
        interactive.Inputs.Should().Contain("\"document\":\"d1\"");
        detached.Status.Should().Be(RunStatus.Queued);
        detached.StartedAt.Should().BeNull();
        detached.IsFinished.Should().BeFalse();
    }

    [Fact]
    public void A_rest__moves_the_run__and_an_end_is_recorded_once_with_its_outputs()
    {
        var run = Run.Create(RunId.New(), Request(), interactive: false, _now);

        run.Rest(RunStatus.Suspended, null, null, 2, _now).Should().BeTrue();
        run.Resume(_now.AddMinutes(1));
        run.Rest(RunStatus.Succeeded, "[1]", null, 4, _now.AddMinutes(2)).Should().BeTrue();
        run.Rest(RunStatus.Succeeded, "[2]", null, 9, _now.AddMinutes(3)).Should().BeFalse("the host may report a rest more than once");

        run.Should().BeEquivalentTo(new { Status = RunStatus.Succeeded, Outputs = "[1]", StepCount = 4, FinishedAt = (DateTimeOffset?)_now.AddMinutes(2), StartedAt = (DateTimeOffset?)_now }, options => options.ExcludingMissingMembers());
        run.IsFinished.Should().BeTrue();
        run.DomainEvents.OfType<RunFinished>().Should().ContainSingle().Which.Status.Should().Be(RunStatus.Succeeded);
        run.DomainEvents.OfType<RunWentToSleep>().Should().ContainSingle("the run suspended once on its way");
    }

    [Theory]
    [InlineData(RunStatus.Succeeded)]
    [InlineData(RunStatus.Failed)]
    [InlineData(RunStatus.Cancelled)]
    [InlineData(RunStatus.Expired)]
    public void An_ended_run__cannot_move_again(RunStatus end)
    {
        var run = Run.Create(RunId.New(), Request(), interactive: true, _now);
        run.Rest(end, null, end == RunStatus.Failed ? "{}" : null, 0, _now);

        FluentActions.Invoking(() => run.Rest(RunStatus.Running, null, null, 0, _now)).Should().Throw<InvalidOperationException>().WithMessage($"*ended {end}*");
        FluentActions.Invoking(() => run.Resume(_now)).Should().Throw<InvalidOperationException>();
        Run.IsTerminal(end).Should().BeTrue();
        Run.IsTerminal(RunStatus.Suspended).Should().BeFalse();
    }

    [Fact]
    public void The_completion__is_published_as_an_integration_event()
    {
        var run = Run.Create(RunId.New(), Request(RunKind.Compile), interactive: true, _now);
        run.Rest(RunStatus.Failed, null, "{}", 1, _now);

        var published = new RunEventMapper().Map(run.DomainEvents[0]).Should().ContainSingle().Subject;

        published.Type.Should().Be(RunCompleted.EventType);
        published.Workspace.Should().Be(run.WorkspaceId);
        published.Payload.Should().Be(new RunCompleted(run.Id, run.WorkspaceId, RunKind.Compile, "general", RunStatus.Failed));
        new RunEventMapper().Map(new OtherEvent(_now)).Should().BeEmpty();
    }

    [Fact]
    public void A_run_that_suspends__publishes_that_it_waits__and_suspending_again_publishes_nothing_more()
    {
        var run = Run.Create(RunId.New(), Request(RunKind.Agent), interactive: true, _now);
        run.Rest(RunStatus.Suspended, null, null, 1, _now);
        run.Rest(RunStatus.Suspended, null, null, 1, _now.AddMinutes(1));

        var published = new RunEventMapper().Map(run.DomainEvents.Should().ContainSingle().Subject).Should().ContainSingle().Subject;

        published.Type.Should().Be(RunSuspended.EventType);
        published.Payload.Should().Be(new RunSuspended(run.Id, run.WorkspaceId, RunKind.Agent, "general"));
    }

    [Theory]
    [InlineData("iteration_child", RunKind.IterationChild)]
    [InlineData("pipeline", RunKind.Pipeline)]
    [InlineData("succeeded", RunStatus.Succeeded)]
    public void An_enumeration__is_read_back_from_its_snake_case_text(string text, object expected) =>
        (expected is RunKind ? (object)EnumText.Parse<RunKind>(text) : EnumText.Parse<RunStatus>(text)).Should().Be(expected);

    [Fact]
    public void An_unknown_text__is_not_read_as_an_enumeration() =>
        FluentActions.Invoking(() => EnumText.Parse<RunKind>("sideways")).Should().Throw<InvalidOperationException>().WithMessage("*sideways*");

    private sealed record OtherEvent(DateTimeOffset OccurredAt) : SharedKernel.Domain.IDomainEvent;
}

[Trait("Category", "Unit")]
public sealed class RunEventProjectorTests
{
    private static readonly RunId _run = RunId.New();

    private static HostEvent Host(string kind, object? payload = null, string? executor = null, long sequence = 5) =>
        new(_run, sequence, new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero), kind, executor, payload is null ? HostEventMapping.Empty : JsonSerializer.SerializeToElement(payload));

    private static HostEvent Custom(WorkflowEvent workflowEvent, string executor = "parser:parse")
    {
        var data = HostEventMapping.Map(workflowEvent);
        return new HostEvent(_run, 7, DateTimeOffset.UnixEpoch, data.Kind, executor, data.Payload);
    }

    [Fact]
    public void Node_events__keep_their_step_port_duration_and_failure()
    {
        var started = RunEventProjector.Project(Custom(new NodeStartedEvent("parse", 3))).Single();
        var completed = RunEventProjector.Project(Custom(new NodeCompletedEvent("parse", "out", TimeSpan.FromMilliseconds(250)))).Single();
        var failed = RunEventProjector.Project(Custom(new NodeFailedEvent("parse", "node.failed", "The file is damaged.", TimeSpan.FromSeconds(2)))).Single();

        started.Should().BeEquivalentTo(new { Run = _run, Sequence = 7L, Type = RunEventTypes.NodeStarted, NodeId = "parse" }, options => options.ExcludingMissingMembers());
        started.Data.GetProperty("step").GetInt32().Should().Be(3);
        started.Data.GetProperty("executorId").GetString().Should().Be("parser:parse");
        completed.Type.Should().Be(RunEventTypes.NodeCompleted);
        completed.Data.GetProperty("port").GetString().Should().Be("out");
        completed.Data.GetProperty("durationMs").GetInt64().Should().Be(250);
        failed.Type.Should().Be(RunEventTypes.NodeFailed);
        failed.Data.GetProperty("code").GetString().Should().Be("node.failed");
        failed.Data.GetProperty("message").GetString().Should().Be("The file is damaged.");
        failed.Data.GetProperty("durationMs").GetInt64().Should().Be(2000);
    }

    [Fact]
    public void The_run_events_of_the_host__become_their_public_events()
    {
        RunEventProjector.Project(Host(HostEventKinds.RunStarted, new { at = 1 })).Single().Type.Should().Be(RunEventTypes.RunStarted);
        RunEventProjector.Project(Host(HostEventKinds.RunSuspended)).Single().Data.GetProperty("reason").GetString().Should().Be("awaiting_input");
        RunEventProjector.Project(Host(HostEventKinds.RunResumed)).Single().Type.Should().Be(RunEventTypes.RunResumed);
        RunEventProjector.Project(Host(HostEventKinds.RunCancelled)).Single().Type.Should().Be(RunEventTypes.RunCancelled);
        RunEventProjector.Project(Host(HostEventKinds.RunExpired)).Single().Type.Should().Be(RunEventTypes.RunExpired);
        var failed = RunEventProjector.Project(Host(HostEventKinds.RunFailed, new { message = "boom", code = "run.step_limit" })).Single();
        failed.Data.GetProperty("detail").GetString().Should().Be("boom");
        failed.Data.GetProperty("code").GetString().Should().Be("run.step_limit");
        RunEventProjector.Project(Host(HostEventKinds.RunFailed)).Single().Data.GetProperty("code").GetString().Should().Be("run.failed");
    }

    [Fact]
    public void A_request__is_an_input_or_an_approval__of_the_node_its_port_names()
    {
        var input = RunEventProjector.Project(Host(HostEventKinds.Request, new { requestId = "r1", portId = "await:ask", data = new { prompt = "Which?" } })).Single();
        var approval = RunEventProjector.Project(Host(HostEventKinds.Request, new { requestId = "r2", portId = "approval:tool-call", data = new { } })).Single();
        var bare = RunEventProjector.Project(Host(HostEventKinds.Request, new { requestId = "r3", portId = "ask" })).Single();

        input.Should().BeEquivalentTo(new { Type = RunEventTypes.InputRequested, NodeId = "ask" }, options => options.ExcludingMissingMembers());
        input.Data.GetProperty("requestId").GetString().Should().Be("r1");
        input.Data.GetProperty("data").GetProperty("prompt").GetString().Should().Be("Which?");
        approval.Type.Should().Be(RunEventTypes.ApprovalRequested);
        approval.NodeId.Should().Be("tool-call");
        bare.NodeId.Should().BeNull();
        bare.Data.GetProperty("data").EnumerateObject().Should().BeEmpty();
    }

    [Theory]
    [InlineData(HostEventKinds.SuperstepStarted)]
    [InlineData(HostEventKinds.SuperstepCompleted)]
    [InlineData(HostEventKinds.ExecutorInvoked)]
    [InlineData(HostEventKinds.ExecutorCompleted)]
    [InlineData(HostEventKinds.ExecutorFailed)]
    [InlineData(HostEventKinds.RunOutput)]
    [InlineData(HostEventKinds.AgentUpdate)]
    public void Framework_events__are_not_public(string kind) =>
        RunEventProjector.Project(Host(kind)).Should().BeEmpty();

    [Fact]
    public void A_custom_event_that_is_not_a_node_event__is_not_public()
    {
        RunEventProjector.Project(Custom(new UnrelatedEvent("x"))).Should().BeEmpty();
        RunEventProjector.Project(Host(HostEventKinds.Custom, new { type = typeof(NodeStartedEvent).FullName, data = "not an object" })).Should().BeEmpty();
        RunEventProjector.Project(Host(HostEventKinds.Custom, new { type = typeof(NodeCompletedEvent).FullName, data = new { NodeId = "n", Duration = "not a duration" } })).Single().Data.GetProperty("durationMs").GetInt64().Should().Be(0);
    }

    private sealed class UnrelatedEvent(string value) : WorkflowEvent(value);
}

[Trait("Category", "Unit")]
public sealed class CompileForRunTests
{
    [Fact]
    public async Task A_canvas_compiled_for_a_run__takes_its_input_as_json__and_runs_from_begin()
    {
        var log = new StubLog();
        var compiled = new CanvasCompiler(Stubs.Catalog(log)).CompileForRun(Stubs.Pipeline(Stubs.LinearNodes, Stubs.LinearEdges), WorkspaceId.New(), EmptyServices.Instance);

        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, JsonSerializer.SerializeToElement(new { document = "d1" }), cancellationToken: TestContext.Current.CancellationToken);
        var events = new List<WorkflowEvent>();
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
        }

        log.Calls.Should().Equal("begin", "parse", "chunk", "index");
        events.OfType<NodeStartedEvent>().First().Step.Should().Be(1);
        events.OfType<ExecutorInvokedEvent>().First().ExecutorId.Should().Be(RunInputExecutor.ExecutorId);
        compiled.Workflow.ToMermaidString().Should().Contain(RunInputExecutor.ExecutorId);
    }
}

[Trait("Category", "Unit")]
public sealed class InProcessWorkflowHostPluginTests
{
    [Fact]
    public void The_plugin__declares_the_workflow_host_port()
    {
        var manifest = new InProcessWorkflowHostPlugin().Manifest;

        manifest.Id.Should().Be("workflowhost.inprocess");
        manifest.Implements.Should().Equal(PortId.WorkflowHost);
        manifest.Validate().IsValid.Should().BeTrue();
        InProcessWorkflowHostPlugin.ProviderKey.Should().Be("inprocess");
    }

    [Fact]
    public void A_notification__is_read_back_as_its_kind_and_run()
    {
        var run = RunId.New();

        RunChannel.Parse(RunChannel.Changed(run)).Should().Be(('e', (RunId?)run));
        RunChannel.Parse(RunChannel.Cancel(run)).Should().Be(('c', (RunId?)run));
        RunChannel.Parse(RunChannel.Pending).Should().Be(('p', (RunId?)null));
        RunChannel.Parse("e|not-a-run").Should().Be(('e', (RunId?)null));
        RunChannel.Parse(string.Empty).Should().Be((' ', (RunId?)null));
    }

    [Fact]
    public async Task A_signal__wakes_the_waiters_of_its_run_only()
    {
        var signals = new RunSignals();
        var run = RunId.New();
        var mine = signals.NextAsync(run, TestContext.Current.CancellationToken);
        var other = signals.NextAsync(RunId.New(), TestContext.Current.CancellationToken);

        signals.Pulse(run);
        signals.Pulse(RunId.New());

        await mine.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        other.IsCompleted.Should().BeFalse();
        signals.NextAsync(run, TestContext.Current.CancellationToken).IsCompleted.Should().BeFalse("a pulse wakes those waiting at the time");
    }
}
