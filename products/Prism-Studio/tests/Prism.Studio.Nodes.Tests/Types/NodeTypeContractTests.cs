using System.Text.Json;
using Prism.Studio.Nodes.Execution;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>T7.1: over real executors, every output a node of a type in final form writes is a value its descriptor declares (L01, section 3), so
/// that a reference the validator accepts finds its value at run time.</summary>
[Trait("Category", "Unit")]
public sealed class NodeTypeContractTests
{
    public static TheoryData<string, string> Nodes => new()
    {
        { "message", """{"text":"Hello {{sys.query}}"}""" },
        { "switch", """{"cases":[{"name":"yes","rule":{"left":"{{sys.query}}","operator":"equals","right":"x"}}]}""" },
        { "text", """{"operation":"split","text":"a,b","delimiters":[","]}""" },
        { "text", """{"operation":"merge","text":"{{sys.query}}!"}""" },
        { "variable-aggregator", """{"sources":["{{sys.query}}"]}""" },
        { "data-operations", """{"operation":"select","input":[{"a":1,"b":2}],"fields":["a"]}""" },
        { "list-operations", """{"operation":"take","input":[1,2,3],"count":2}""" },
    };

    [Theory]
    [MemberData(nameof(Nodes))]
    public async Task Every_output_of_a_node_is_one_its_descriptor_declares(string type, string config)
    {
        var flow = Flow([Begin(), new { id = "node", type, config = JsonElement.Parse(config) }], [Edge("begin", "node")]);

        var run = await RunAsync(flow, new AgentRunInput { Query = "x" });

        run.Failures.Should().BeEmpty();
        var declared = Catalogue.Find(type, Canvas.CanvasKind.Flow)!.OutputValues.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var outputs = run.Outputs("node");
        outputs.ValueKind.Should().Be(JsonValueKind.Object);
        outputs.EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(declared, $"{type} writes only what its descriptor declares");
    }

    [Fact]
    public async Task Begin_writes_what_its_descriptor_declares()
    {
        var run = await RunAsync(Flow([Begin()], []), new AgentRunInput { Query = "x" });

        var declared = Catalogue.Find("begin", Canvas.CanvasKind.Flow)!.OutputValues.Select(v => v.Name);
        run.Outputs("begin").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(declared);
    }

    [Fact]
    public void Every_type_in_final_form_has_a_descriptor_and_the_wiring_refuses_a_type_this_host_does_not_run()
    {
        foreach (var factory in FinalFactories)
        {
            Factories.Descriptor(factory.TypeId).TypeId.Should().Be(factory.TypeId);
        }

        var model = Flow([Begin(), Node("ask", "model", new { model = "default", prompt = "x" })], [Edge("begin", "ask")]);
        var wire = () => new FlowWiring(Factories).Wire(Read(model), "test", Acme, NoServices.Instance);
        wire.Should().Throw<InvalidOperationException>().WithMessage("*'model' is not available in this host*");
    }
}

/// <summary>T7.1: the pack's registration gives the types in final form, the containers, and the wiring.</summary>
[Trait("Category", "Unit")]
public sealed class NodesRegistrationTests
{
    [Fact]
    public async Task The_pack_registers_its_types_and_a_flow_of_them_is_wired_from_the_services()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddStudioNodes();
        services.AddStudioNodes();
        await using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        var factories = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<NodeFactories>(provider);
        factories.Types.Should().BeEquivalentTo([.. FinalFactories.Select(f => f.TypeId), "delay", "wait-event", "subflow", "await-response", "model", "categorize", "http-request", "code", "document-generator"], "registered twice, each type is there once");
        var wiring = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<FlowWiring>(provider);
        var compiled = wiring.Wire(Read(Flow([Begin(), Node("say", "message", new { text = "hi" })], [Edge("begin", "say")])), "test", Acme, provider);
        compiled.NodeMap.Keys.Should().BeEquivalentTo(["begin", "say"]);
    }
}
