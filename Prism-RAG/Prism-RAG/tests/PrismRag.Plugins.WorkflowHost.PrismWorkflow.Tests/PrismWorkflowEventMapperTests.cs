using System.Text.Json;
using Prism.Workflows.Abstractions;
using PrismRag.Abstractions.Agents;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

[Trait("Category", "Unit")]
public sealed class PrismWorkflowEventMapperTests
{
    private static readonly RunId _run = RunId.New();

    public static TheoryData<string, string, string> Kinds => new()
    {
        { WorkflowEventTypes.WorkflowStarted, """{"resumed":false}""", HostEventKinds.RunStarted },
        { WorkflowEventTypes.WorkflowStarted, """{"resumed":true}""", HostEventKinds.RunResumed },
        { WorkflowEventTypes.SuperstepStarted, """{"superstep":0}""", HostEventKinds.SuperstepStarted },
        { WorkflowEventTypes.SuperstepCompleted, """{"superstep":0}""", HostEventKinds.SuperstepCompleted },
        { WorkflowEventTypes.ExecutorInvoked, """{"executorId":"start"}""", HostEventKinds.ExecutorInvoked },
        { WorkflowEventTypes.ExecutorCompleted, """{"executorId":"start"}""", HostEventKinds.ExecutorCompleted },
        { WorkflowEventTypes.ExecutorFailed, """{"exceptionType":"InvalidOperationException","message":"no"}""", HostEventKinds.ExecutorFailed },
        { WorkflowEventTypes.AgentUpdate, """{"text":"Par","contents":[{"$type":"text","text":"Par"}]}""", HostEventKinds.AgentUpdate },
        { WorkflowEventTypes.AgentResponse, """{"text":"Paris"}""", HostEventKinds.RunOutput },
        { WorkflowEventTypes.WorkflowOutput, """{"result":"{\"value\":3}"}""", HostEventKinds.RunOutput },
        { WorkflowEventTypes.RequestPending, """{"requestId":"r1","portId":"ask","data":{"q":1}}""", HostEventKinds.Request },
        { WorkflowEventTypes.WorkflowWaiting, """{"status":"AwaitingInput"}""", HostEventKinds.RunSuspended },
        { WorkflowEventTypes.InstanceCancelled, """{"reason":"no"}""", HostEventKinds.RunCancelled },
        { WorkflowEventTypes.InstanceCancelled, """{"reason":"run.expired","expired":true}""", HostEventKinds.RunExpired },
        { WorkflowEventTypes.WorkflowTerminated, """{"status":"DeadStopped","reason":"InvalidOperationException: no"}""", HostEventKinds.RunFailed },
        { WorkflowEventTypes.WorkflowTerminated, """{"status":"Failed","reason":"TimeoutException: late"}""", HostEventKinds.RunFailed },
        { WorkflowEventTypes.WorkflowTerminated, """{"status":"Cancelled"}""", HostEventKinds.RunCancelled },
        { WorkflowEventTypes.WorkflowTerminated, """{"status":"Completed"}""", HostEventKinds.Custom },
        { WorkflowEventTypes.RequestAnswered, """{"requestId":"r1"}""", HostEventKinds.Custom },
        { WorkflowEventTypes.ApprovalRequested, """{"approvalId":"a1"}""", HostEventKinds.Custom },
        { WorkflowEventTypes.WorkflowWarning, """{"message":"slow"}""", HostEventKinds.Custom },
        { WorkflowEventTypes.LlmCompleted, """{"model":"m"}""", HostEventKinds.Custom },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_prism_workflow_event_type__maps_to_its_host_event_kind(string type, string payload, string kind)
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(type, payload, sequence: 7));

        mapped.Kind.Should().Be(kind);
        mapped.Sequence.Should().Be(7, "the host's sequence is Prism Workflow's");
        mapped.Run.Should().Be(_run);
    }

    [Fact]
    public void An_unknown_type__maps_to_custom__with_its_name_and_payload_kept()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope("something.new", """{"x":1}"""));

        mapped.Kind.Should().Be(HostEventKinds.Custom);
        mapped.Payload.GetProperty("type").GetString().Should().Be("something.new");
        mapped.Payload.GetProperty("data").GetProperty("x").GetInt32().Should().Be(1);
    }

    [Fact]
    public void An_executor_s_own_event__keeps_its_type_name_and_every_property_as_the_built_in_host_does()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(
            "custom.node-started",
            """{"executorId":null,"eventType":"PrismRag.AI.Canvas.NodeStartedEvent","data":"begin","properties":{"NodeId":"begin","Step":2}}"""));

        mapped.Kind.Should().Be(HostEventKinds.Custom);
        mapped.Payload.GetProperty("type").GetString().Should().Be("PrismRag.AI.Canvas.NodeStartedEvent");
        mapped.Payload.GetProperty("data").GetProperty("Step").GetInt32().Should().Be(2);
    }

    [Fact]
    public void An_output__is_the_output_itself__not_its_text()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(WorkflowEventTypes.WorkflowOutput, """{"executorId":"finish","result":"{\"value\":3}"}"""));

        mapped.Payload.GetProperty("value").GetInt32().Should().Be(3);
    }

    [Fact]
    public void A_request__carries_its_id_port_and_data()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(WorkflowEventTypes.RequestPending, """{"requestId":"r1","portId":"input:ask","data":{"tag":"t"}}"""));

        mapped.Payload.GetProperty("requestId").GetString().Should().Be("r1");
        mapped.Payload.GetProperty("portId").GetString().Should().Be("input:ask");
        mapped.Payload.GetProperty("data").GetProperty("tag").GetString().Should().Be("t");
    }

    [Fact]
    public void An_agent_update__carries_its_typed_contents_for_the_run_event_projector()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(WorkflowEventTypes.AgentUpdate, """{"executorId":"agent:a","text":"Par","contents":[{"$type":"text","text":"Par"}]}""", executor: "agent:a"));

        mapped.ExecutorId.Should().Be("agent:a");
        mapped.Payload.GetProperty("contents")[0].GetProperty("$type").GetString().Should().Be("text");
    }

    [Fact]
    public void A_failure__carries_its_reason_as_the_message()
    {
        var mapped = PrismWorkflowEventMapper.Map(_run, Envelope(WorkflowEventTypes.WorkflowTerminated, """{"status":"DeadStopped","reason":"InvalidOperationException: the node failed"}"""));

        mapped.Payload.GetProperty("message").GetString().Should().Be("InvalidOperationException: the node failed");
    }

    private static EventEnvelope Envelope(string type, string payload, long sequence = 1, string? executor = null) => new()
    {
        InstanceId = "inst_1",
        Sequence = sequence,
        EventType = type,
        ExecutorId = executor,
        PayloadJson = payload,
        OccurredAt = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
    };
}

[Trait("Category", "Unit")]
public sealed class SourceBackedWorkflowRegistryTests
{
    private readonly SourceBackedWorkflowRegistry _registry = new(new PrismRag.Testing.Plugins.KitWorkflows());

    [Fact]
    public async Task A_definition_unknown_at_start_up__resolves_when_first_asked_for()
    {
        var reference = new WorkflowRef("agent-42", "sha-1", RunKind.Agent);

        var resolved = await _registry.FindAsync(new WorkflowLookup(SourceBackedWorkflowRegistry.NameOf(reference), "sha-1", "ws_1"), TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Definition.Name.Should().Be("agent/agent-42");
        resolved.Definition.Version.Should().Be("sha-1");
        resolved.Definition.ContextType.Should().Be<JsonElement>();
        resolved.TenantId.Should().BeNull("a definition is shared; its graph is built for each run with the run's workspace");
    }

    [Fact]
    public async Task Two_versions_of_one_definition__are_kept_apart()
    {
        var name = SourceBackedWorkflowRegistry.NameOf(new WorkflowRef("pipe-1", "v1", RunKind.Pipeline));

        var first = await _registry.FindAsync(new WorkflowLookup(name, "v1", null), TestContext.Current.CancellationToken);
        var second = await _registry.FindAsync(new WorkflowLookup(name, "v2", null), TestContext.Current.CancellationToken);

        first!.Definition.Version.Should().Be("v1");
        second!.Definition.Version.Should().Be("v2");
        SourceBackedWorkflowRegistry.RefOf(name, "v2").Should().Be(new WorkflowRef("pipe-1", "v2", RunKind.Pipeline));
    }

    [Theory]
    [InlineData("no-separator", "v1")]
    [InlineData("robot/def", "v1")]
    [InlineData("agent/", "v1")]
    [InlineData("agent/def", null)]
    [InlineData("1/def", "v1")]
    public async Task A_name_the_source_does_not_know__yields_the_registry_s_not_found(string name, string? version) =>
        (await _registry.FindAsync(new WorkflowLookup(name, version, null), TestContext.Current.CancellationToken)).Should().BeNull();

    [Theory]
    [InlineData(RunKind.Agent, "agent/d")]
    [InlineData(RunKind.Pipeline, "pipeline/d")]
    [InlineData(RunKind.Compile, "compile/d")]
    [InlineData(RunKind.IterationChild, "iteration_child/d")]
    public void A_reference__round_trips_through_its_name(RunKind kind, string name)
    {
        var reference = new WorkflowRef("d", "h", kind);

        SourceBackedWorkflowRegistry.NameOf(reference).Should().Be(name);
        SourceBackedWorkflowRegistry.RefOf(name, "h").Should().Be(reference);
    }
}
