using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>What the node fixtures share: no platform services, and settings the schemas refuse.</summary>
public abstract class FlowNodeFixture : NodeFactoryFixture
{
    public override IServiceProvider Services => NoServices.Instance;

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { text = new[] { 1 }, prompt = 2, cases = "x", operation = "spin", assignments = 3, sources = 4, mode = "chat" });
}

public sealed class BeginFlowNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new BeginNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { mode = "task", inputs = new[] { new { name = "topic", type = "text" } } });

    public override IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState =>
        new Dictionary<(string Scope, string Key), JsonElement> { [(RunInputExecutor.StateScope, RunInputExecutor.StateKey)] = new AgentRunInput { Query = "q", Inputs = JsonSerializer.SerializeToElement(new { topic = "t" }) }.ToJson() };
}

public sealed class MessageNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new MessageNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { text = "Hello" });
}

public sealed class SwitchNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new SwitchNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { cases = new[] { new { name = "yes", condition = new { kind = "condition", left = 1, @operator = "equals", right = 2 } } } });
}

public sealed class TextNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new TextNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { operation = "split", text = "a,b", delimiters = new[] { "," } });
}

public sealed class VariableAssignerNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new VariableAssignerNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { assignments = new[] { new { variable = "conv.seen", operation = "set", value = true } } });
}

public sealed class VariableAggregatorNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new VariableAggregatorNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { sources = new object?[] { null, "x" } });
}

[Trait("Category", "Conformance")]
public sealed class BeginFlowNodeConformance(BeginFlowNodeFixture fixture) : NodeFactoryConformanceTests<BeginFlowNodeFixture>(fixture), IClassFixture<BeginFlowNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class MessageNodeConformance(MessageNodeFixture fixture) : NodeFactoryConformanceTests<MessageNodeFixture>(fixture), IClassFixture<MessageNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class SwitchNodeConformance(SwitchNodeFixture fixture) : NodeFactoryConformanceTests<SwitchNodeFixture>(fixture), IClassFixture<SwitchNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class TextNodeConformance(TextNodeFixture fixture) : NodeFactoryConformanceTests<TextNodeFixture>(fixture), IClassFixture<TextNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class VariableAssignerNodeConformance(VariableAssignerNodeFixture fixture) : NodeFactoryConformanceTests<VariableAssignerNodeFixture>(fixture), IClassFixture<VariableAssignerNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class VariableAggregatorNodeConformance(VariableAggregatorNodeFixture fixture) : NodeFactoryConformanceTests<VariableAggregatorNodeFixture>(fixture), IClassFixture<VariableAggregatorNodeFixture>;
