using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>What the nodes do at the edges of their settings, and the variable assigner inside a loop.</summary>
[Trait("Category", "Unit")]
public sealed class NodeEdgeTests
{
    [Fact]
    public async Task Begin_without_a_mode_is_conversational__a_message_of_a_number_is_its_text__and_a_file_without_a_type_or_length_is_handed_over()
    {
        var canvas = Canvas(
            [Begin(new { }), Node("say", "message", new { text = "{{sys.conversation_turns}}", attachments = new[] { new { name = "f.bin", blobKey = "ws/x/run/y/f.bin" } } })],
            [Edge("begin", "say")]);

        var run = await RunAsync(canvas, new AgentRunInput { ConversationTurns = 4 });

        run.Outputs("begin").GetProperty("mode").GetString().Should().Be("conversational");
        run.Content.Should().Be("4");
        var file = run.Events.OfType<NodeAttachmentEvent>().Single();
        (file.MediaType, file.SizeBytes).Should().Be(("application/octet-stream", 0L));
    }

    [Fact]
    public async Task A_text_that_is_a_number_merges_as_its_text__and_one_that_is_nothing_splits_into_nothing()
    {
        var canvas = Canvas(
            [Begin(), Node("merge", "text", new { operation = "merge", text = "{{sys.conversation_turns}}" }), Node("split", "text", new { operation = "split", text = "{{conv.missing}}" })],
            [Edge("begin", "merge"), Edge("merge", "split")],
            new { conversation = new[] { new { key = "missing", type = "string" } } });

        var run = await RunAsync(canvas, new AgentRunInput { ConversationTurns = 7 });

        run.Outputs("merge").GetProperty("text").GetString().Should().Be("7");
        run.Outputs("split").GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void Settings_that_are_not_an_object__a_case_without_a_name_or_a_kind__and_an_assignment_without_a_variable_are_found()
    {
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);

        new SwitchNodeFactory().Validate(new NodeDefinition("s", "switch", J.Parse("[]")), graph).IsValid.Should().BeTrue();
        new SwitchNodeFactory().Validate(new NodeDefinition("s", "switch", J.Parse("""{"cases":[{"condition":{"left":1,"operator":"equals"}},"loose"]}""")), graph).Issues.Should().HaveCount(2);
        new VariableAssignerNodeFactory().Validate(new NodeDefinition("a", "variable-assigner", J.Parse("[]")), graph).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_value_is_typed_by_what_it_holds_when_the_variable_declares_no_type()
    {
        VariableAssignerNodeFactory.Apply("set", J.Parse("true"), J.Parse("\"x\""), null).Problem.Should().Contain("boolean");
        VariableAssignerNodeFactory.Apply("set", J.Parse("{}"), J.Parse("{\"a\":1}"), null).Problem.Should().BeNull();
        VariableAssignerNodeFactory.Apply("set", J.Parse("1"), J.Parse("2"), null).Problem.Should().BeNull();
        VariableAssignerNodeFactory.Apply("add", J.Parse("\"text\""), J.Parse("2"), null).Problem.Should().Contain("number");
        VariableAssignerNodeFactory.Apply("add", J.Parse("1"), J.Parse("\"2\""), null).Problem.Should().Contain("number");
        VariableAssignerNodeFactory.Apply("append", J.Parse("[]"), null, "array").Problem.Should().Contain("takes a value");
    }

    [Fact]
    public async Task Inside_a_loop__a_loop_variable_is_changed_by_the_type_the_loop_declares()
    {
        var document = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"agent","nodes":[
              {"id":"begin","type":"begin"},
              {"id":"loop","type":"loop","config":{"variables":[{"name":"index","type":"number"},{"name":"notes"}]},"body":{"nodes":[
                {"id":"assign","type":"variable-assigner","config":{}}],"edges":[]}}
            ],"edges":[{"from":"begin","to":"loop"}]}
            """);

        var counted = await RunAloneAsync(document, """{"assignments":[{"variable":"loop.index","operation":"add","value":2},{"variable":"loop.undeclared","operation":"set","value":"x"},{"variable":"loop.notes","operation":"append","value":"n"}]}""");
        var refused = await RunAloneAsync(document, """{"assignments":[{"variable":"loop.index","operation":"set","value":"text"}]}""");
        var outside = await RunAloneAsync(document, """{"assignments":[{"variable":"loop.index","operation":"add","value":1}]}""", loop: null);
        var undeclared = await RunAloneAsync(document with { Nodes = [document.Nodes[0]] }, """{"assignments":[{"variable":"loop.index","operation":"add","value":1}]}""");
        var nowhere = await RunAloneAsync(document, """{"assignments":[{"variable":"sys.query","operation":"set","value":"x"}]}""");

        counted.OfType<NodeFailedEvent>().Should().BeEmpty();
        counted.OfType<NodeCompletedEvent>().Should().ContainSingle();
        refused.OfType<NodeFailedEvent>().Single().Message.Should().Contain("number");
        outside.OfType<NodeFailedEvent>().Single().Message.Should().Contain("not in a loop");
        undeclared.OfType<NodeFailedEvent>().Should().BeEmpty();
        nowhere.OfType<NodeFailedEvent>().Single().Message.Should().Contain("is not a variable");
    }

    // Runs the assigner alone, placed in the loop of the document, from an activation.
    private static async Task<List<WorkflowEvent>> RunAloneAsync(CanvasDocument document, string config, string? loop = "loop")
    {
        var placement = new CanvasNodePlacement(document, "assign", LoopNodeId: loop);
        var definition = new NodeDefinition("assign", "variable-assigner", J.Parse(config));
        var node = new VariableAssignerNodeFactory().CreateExecutor(definition, new AloneContext(new PlacementServices(placement)));
        ExecutorBinding start = new StartExecutor();
        var workflow = new WorkflowBuilder(start).AddEdge(start, node).Build();
        var events = new List<WorkflowEvent>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "go", cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
        }

        return events;
    }

    private sealed class PlacementServices(CanvasNodePlacement placement) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(CanvasNodePlacement) ? placement : null;
    }

    private sealed class AloneContext(IServiceProvider services) : NodeBuildContext
    {
        public override WorkspaceId Workspace { get; } = WorkspaceId.New();

        public override string ExecutorId => "variable-assigner:assign";

        public override GraphValidationContext Graph { get; } = new(NodeCategory.Agent, [], []);

        public override IServiceProvider Services => services;
    }

    private sealed class StartExecutor() : Executor<string>("start")
    {
        public override ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            context.SendMessageAsync(new NodeActivation("start", CanvasEdge.DefaultPort, 0), targetId: null, cancellationToken);

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
            base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
    }
}
