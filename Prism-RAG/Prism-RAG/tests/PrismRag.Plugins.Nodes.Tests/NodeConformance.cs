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

/// <summary>What the model node fixtures share: a gateway whose chat model echoes, a decision model and a retrieval service.</summary>
public abstract class ModelNodeFixture : NodeFactoryFixture
{
    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services = ModelServices.Build(
        new FakeModels(new PrismRag.Testing.Models.ScriptedChatClient { EchoWhenUnscripted = true }, FakeReranker.Fixed(0.9, 0.1)),
        collection => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<PrismRag.Retrieval.Contracts.IRetrievalService>(collection, new FakeRetrieval(FakeRetrieval.Chunk("Oslo is the capital."))));

    public override IServiceProvider Services => _services;

    public override async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class AgentNodeFixture : ModelNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new AgentNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { systemPrompt = "Be brief.", userPrompt = "Hello", history = false, maxReflectionRounds = 3 });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { model = 1, maxReflectionRounds = 0, compaction = "sometimes" });
}

public sealed class CategorizeNodeFixture : ModelNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new CategorizeNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { query = "An invoice", decisionModel = "judge@main@local", categories = new[] { new { name = "billing" }, new { name = "support" } } });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { categories = "billing" });
}

public sealed class RetrievalNodeFixture : ModelNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new RetrievalNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { query = "Capital?", datasets = new[] { PrismRag.SharedKernel.Ids.DatasetId.New().ToString() } });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { datasets = 3, settings = "all" });
}

[Trait("Category", "Conformance")]
public sealed class AgentNodeConformance(AgentNodeFixture fixture) : NodeFactoryConformanceTests<AgentNodeFixture>(fixture), IClassFixture<AgentNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class CategorizeNodeConformance(CategorizeNodeFixture fixture) : NodeFactoryConformanceTests<CategorizeNodeFixture>(fixture), IClassFixture<CategorizeNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class RetrievalNodeConformance(RetrievalNodeFixture fixture) : NodeFactoryConformanceTests<RetrievalNodeFixture>(fixture), IClassFixture<RetrievalNodeFixture>;
