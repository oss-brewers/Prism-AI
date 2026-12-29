using System.Text.Json;
using Prism.Studio.Extensions.Testing;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Prism.Studio.Runtime.Guardrails;
using Prism.Studio.Runtime.Tools;

namespace Prism.Studio.Extensions.Testing.Tests;

// TCK-NODE over Studio's own node pack: each type in final form with a valid configuration, and the effect nodes through the kit's ledger.

public sealed class MessageNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new MessageNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"text":"Hello {{sys.query}}"}""");
}

public sealed class SwitchNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new SwitchNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"cases":[{"name":"yes","rule":{"left":"{{sys.query}}","operator":"equals","right":"x"}}]}""");
}

public sealed class TextNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new TextNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"operation":"split","text":"a,b","delimiters":[","]}""");
}

public sealed class AggregatorNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new VariableAggregatorNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"sources":["{{sys.query}}"]}""");
}

public sealed class DataNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new DataOperationsNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"operation":"select","input":[{"a":1,"b":2}],"fields":["a"]}""");
}

public sealed class ListNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new ListOperationsNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"operation":"take","input":[1,2,3],"count":2}""");
}

public sealed class ModelNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new ModelNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"model":"default","prompt":"Say hello to {{sys.query}}"}""");

    public override bool HasEffect => true;
}

public sealed class HttpNode : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new HttpRequestNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"method":"POST","url":"https://orders.example/notes","body":"{{sys.query}}"}""");

    public override bool HasEffect => true;
}

public sealed class MessageNodeConformance(MessageNode fixture) : NodeTypeConformanceTests<MessageNode>(fixture), IClassFixture<MessageNode>;

public sealed class SwitchNodeConformance(SwitchNode fixture) : NodeTypeConformanceTests<SwitchNode>(fixture), IClassFixture<SwitchNode>;

public sealed class TextNodeConformance(TextNode fixture) : NodeTypeConformanceTests<TextNode>(fixture), IClassFixture<TextNode>;

public sealed class AggregatorNodeConformance(AggregatorNode fixture) : NodeTypeConformanceTests<AggregatorNode>(fixture), IClassFixture<AggregatorNode>;

public sealed class DataNodeConformance(DataNode fixture) : NodeTypeConformanceTests<DataNode>(fixture), IClassFixture<DataNode>;

public sealed class ListNodeConformance(ListNode fixture) : NodeTypeConformanceTests<ListNode>(fixture), IClassFixture<ListNode>;

public sealed class ModelNodeConformance(ModelNode fixture) : NodeTypeConformanceTests<ModelNode>(fixture), IClassFixture<ModelNode>;

public sealed class HttpNodeConformance(HttpNode fixture) : NodeTypeConformanceTests<HttpNode>(fixture), IClassFixture<HttpNode>;

// TCK-TOOLSOURCE over the runtime pack's own sources.

public sealed class BuiltinSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new BuiltinToolSource();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"tool":"http_fetch","hosts":["docs.example"]}""");

    // A built-in tool's plan carries the tool's own descriptor, as the catalogue seeds it.
    public override Plans.ToolPlan Plan(JsonElement settings) => base.Plan(settings) with
    {
        Descriptor = Source.BuiltIns.Single(b => b.Settings.GetProperty("tool").GetString() == settings.GetProperty("tool").GetString()).Descriptor,
    };
}

public sealed class HttpSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new HttpToolSource(new GuardedHttpClientFactory(new OutboundHttpOptions()));

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"method":"GET","url":"https://orders.invalid/orders/{query}"}""");
}

public sealed class BuiltinSourceConformance(BuiltinSource fixture) : ToolSourceConformanceTests<BuiltinSource>(fixture), IClassFixture<BuiltinSource>;

public sealed class HttpSourceConformance(HttpSource fixture) : ToolSourceConformanceTests<HttpSource>(fixture), IClassFixture<HttpSource>;

// TCK-GUARDRAIL over the guardrail pack: each that judges without a model.

public sealed class PiiMask : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new PiiMaskFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"kinds":["email","card"]}""");
}

public sealed class PatternBlock : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new PatternBlockFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"ignoreCase":true,"patterns":["forbidden word"]}""");
}

public sealed class LengthLimit : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new LengthLimitFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"maxCharacters":500}""");
}

public sealed class OutputSchemaCheck : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new OutputSchemaFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("{}");

    public override JsonElement? OutputSchema => JsonElement.Parse("""{"type":"string"}""");

    // The answer is checked as JSON against the schema: a JSON string.
    public override string AllowedText => "\"The library opens at nine on Saturday.\"";
}

public sealed class InjectionDetect : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new InjectionDetectFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"rules":true}""");
}

public sealed class PiiMaskConformance(PiiMask fixture) : GuardrailConformanceTests<PiiMask>(fixture), IClassFixture<PiiMask>;

public sealed class PatternBlockConformance(PatternBlock fixture) : GuardrailConformanceTests<PatternBlock>(fixture), IClassFixture<PatternBlock>;

public sealed class LengthLimitConformance(LengthLimit fixture) : GuardrailConformanceTests<LengthLimit>(fixture), IClassFixture<LengthLimit>;

public sealed class OutputSchemaConformance(OutputSchemaCheck fixture) : GuardrailConformanceTests<OutputSchemaCheck>(fixture), IClassFixture<OutputSchemaCheck>;

public sealed class InjectionDetectConformance(InjectionDetect fixture) : GuardrailConformanceTests<InjectionDetect>(fixture), IClassFixture<InjectionDetect>;

/// <summary>T12.2: the node pack's extensions of the plugin builder register a type's factory with its descriptor, and a container's compiler.</summary>
public sealed class NodePluginsTests
{
    [Fact]
    public void A_node_type_joins_the_catalogue_and_the_runtime__and_a_container_its_compilers()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        new StudioPluginBuilder(services).AddNode<Described>().AddContainer<LoopContainerCompiler>();

        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<IWorkflowNodeFactory>(provider).Should().ContainSingle().Which.Should().BeOfType<Described>();
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<Nodes.INodeDescriptorSource>(provider).Should().ContainSingle()
            .Which.Describe().Should().ContainSingle().Which.TypeId.Should().Be("tck.described");
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetServices<IContainerNodeCompiler>(provider).Should().ContainSingle();
        FluentActions.Invoking(() => Nodes.NodePlugins.AddNode<Described>(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => Nodes.NodePlugins.AddContainer<LoopContainerCompiler>(null!)).Should().Throw<ArgumentNullException>();
    }

    public sealed class Described : IDescribedNodeFactory
    {
        public string TypeId => "tck.described";

        public Nodes.NodeDescriptor Descriptor { get; } = new() { TypeId = "tck.described", DisplayName = "Described", Category = "data" };

        public Microsoft.Agents.AI.Workflows.Executor CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException();
    }
}
