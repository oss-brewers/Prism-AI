using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Abstractions.Tests.Agents;

public sealed class GraphValidationContextTests
{
    private static readonly JsonElement _noConfig = JsonDocument.Parse("{}").RootElement.Clone();

    [Fact]
    public void Edges__are_found_by_the_node_and_the_port_they_touch()
    {
        var graph = Graph();

        graph.IncomingEdges("answer").Should().HaveCount(2);
        graph.IncomingEdges("answer", "context").Should().ContainSingle().Which.SourceNodeId.Should().Be("retrieve");
        graph.IncomingEdges("start").Should().BeEmpty();
        graph.OutgoingEdges("start").Should().HaveCount(2);
        graph.OutgoingEdges("start", "missing").Should().BeEmpty();
        graph.OutgoingEdges("retrieve", "chunks").Should().ContainSingle().Which.TargetNodeId.Should().Be("answer");
    }

    [Fact]
    public void FindNode__returns_the_node_or_null()
    {
        var graph = Graph();

        graph.FindNode("retrieve")!.TypeId.Should().Be("knowledge.retrieve");
        graph.FindNode("missing").Should().BeNull();
        graph.GraphKind.Should().Be(NodeCategory.Agent);
        graph.Nodes.Should().HaveCount(3);
        graph.Edges.Should().HaveCount(3);
    }

    [Fact]
    public void Constructor__two_nodes_with_one_id__are_refused()
    {
        var act = () => new GraphValidationContext(
            NodeCategory.Agent,
            [new NodeDefinition("a", "t", _noConfig), new NodeDefinition("a", "u", _noConfig)],
            []);

        act.Should().Throw<ArgumentException>();
    }

    private static GraphValidationContext Graph() => new(
        NodeCategory.Agent,
        [
            new NodeDefinition("start", "flow.start", _noConfig),
            new NodeDefinition("retrieve", "knowledge.retrieve", _noConfig) { DisplayName = "Find passages" },
            new NodeDefinition("answer", "agent.llm", _noConfig),
        ],
        [
            new GraphEdge("start", "out", "retrieve", "query"),
            new GraphEdge("start", "out", "answer", "question"),
            new GraphEdge("retrieve", "chunks", "answer", "context"),
        ]);
}

public sealed class PluginBuilderAgentExtensionsTests
{
    [Fact]
    public void AddToolProvider__registers_the_provider_once()
    {
        var builder = new FakePluginBuilder();

        builder.AddToolProvider<ToolProvider>().AddToolProvider<ToolProvider>().Should().BeSameAs(builder);

        builder.Services.Should().ContainSingle(service =>
            service.ServiceType == typeof(IAgentToolProvider) && service.ImplementationType == typeof(ToolProvider) && service.Lifetime == ServiceLifetime.Singleton);
    }

    [Fact]
    public void AddNodeFactory__registers_the_factory_once()
    {
        var builder = new FakePluginBuilder();

        builder.AddNodeFactory<NodeFactory>().AddNodeFactory<NodeFactory>().Should().BeSameAs(builder);

        builder.Services.Should().ContainSingle(service =>
            service.ServiceType == typeof(IWorkflowNodeFactory) && service.ImplementationType == typeof(NodeFactory));
    }

    [Fact]
    public void AddContextProviderFactory__registers_the_factory_once()
    {
        var builder = new FakePluginBuilder();

        builder.AddContextProviderFactory<ContextFactory>().AddContextProviderFactory<ContextFactory>().Should().BeSameAs(builder);

        builder.Services.Should().ContainSingle(service =>
            service.ServiceType == typeof(IContextProviderFactory) && service.ImplementationType == typeof(ContextFactory));
    }

    [Fact]
    public void Registrations__resolve_from_the_container()
    {
        var builder = new FakePluginBuilder();
        builder.AddToolProvider<ToolProvider>().AddNodeFactory<NodeFactory>().AddContextProviderFactory<ContextFactory>();

        using var provider = builder.Services.BuildServiceProvider();

        provider.GetServices<IAgentToolProvider>().Should().ContainSingle().Which.Describe().Should().ContainSingle().Which.Name.Should().Be("echo");
        provider.GetServices<IWorkflowNodeFactory>().Should().ContainSingle().Which.Descriptor.TypeId.Should().Be("test.node");
        provider.GetServices<IContextProviderFactory>().Should().ContainSingle().Which.Id.Should().Be("test.context");
    }

    [Fact]
    public void Extensions__a_missing_builder__is_refused()
    {
        IPluginBuilder builder = null!;
        var acts = new Action[]
        {
            () => builder.AddToolProvider<ToolProvider>(),
            () => builder.AddNodeFactory<NodeFactory>(),
            () => builder.AddContextProviderFactory<ContextFactory>(),
        };

        foreach (var act in acts)
        {
            act.Should().Throw<ArgumentNullException>();
        }
    }

    private sealed class ToolProvider : IAgentToolProvider
    {
        public IReadOnlyList<ToolDescriptor> Describe() => [new ToolDescriptor { Name = "echo", Description = "Returns what it is given." }];

        public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<AITool>>([]);
    }

    private sealed class NodeFactory : IWorkflowNodeFactory
    {
        public NodeDescriptor Descriptor { get; } = new()
        {
            TypeId = "test.node",
            DisplayName = "Test node",
            Category = NodeCategory.Shared,
            Inputs = [new NodePort("in", "text")],
            Outputs = [new NodePort("out", "text", IsRequired: false, AllowsMultiple: true)],
        };

        public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

        public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException();
    }

    private sealed class ContextFactory : IContextProviderFactory
    {
        public string Id => "test.context";

        public AIContextProvider Create(ContextProviderActivationContext context) => throw new NotSupportedException();
    }

    /// <summary>The smallest builder that has a service collection. The port registrations are not what is under test here.</summary>
    private sealed class FakePluginBuilder : IPluginBuilder
    {
        public IServiceCollection Services { get; } = new ServiceCollection();

        public IConfiguration Configuration => throw new NotSupportedException();

        public IHostEnvironment Environment => throw new NotSupportedException();

        public IPluginBuilder AddSearchIndexProvider<T>(string key)
            where T : class, PrismRag.Abstractions.Search.ISearchIndexProvider => this;

        public IPluginBuilder AddBlobStore<T>(string key)
            where T : class, PrismRag.Abstractions.Storage.IBlobStore => this;

        public IPluginBuilder AddJobQueue<T>(string key)
            where T : class, PrismRag.Abstractions.Messaging.IJobQueue => this;

        public IPluginBuilder AddEventBus<T>(string key)
            where T : class, PrismRag.Abstractions.Messaging.IEventBus => this;

        public IPluginBuilder AddLeaseProvider<T>(string key)
            where T : class, PrismRag.Abstractions.Messaging.ILeaseProvider => this;

        public IPluginBuilder AddSecretStore<T>(string key)
            where T : class, PrismRag.Abstractions.Security.ISecretStore => this;

        public IPluginBuilder AddCodeSandbox<T>(string key)
            where T : class, PrismRag.Abstractions.Sandbox.ICodeSandbox => this;

        public IPluginBuilder AddUsageSink<T>(string key)
            where T : class, PrismRag.Abstractions.Operations.IUsageSink => this;

        public List<(PortId Port, string Key, Type Service, Type Implementation)> Providers { get; } = [];

        public IPluginBuilder AddProvider<TPort, TImplementation>(PortId port, string key)
            where TPort : class
            where TImplementation : class, TPort
        {
            Providers.Add((port, key, typeof(TPort), typeof(TImplementation)));
            return this;
        }

        public IPluginBuilder AddModelProvider<T>()
            where T : class, PrismRag.Abstractions.Models.IModelProviderPlugin => this;

        public IPluginBuilder AddDocumentParser<T>()
            where T : class, PrismRag.Abstractions.Documents.IDocumentParser => this;

        public IPluginBuilder AddLayoutAnalyzer<T>()
            where T : class, PrismRag.Abstractions.Documents.ILayoutAnalyzer => this;

        public IPluginBuilder AddChunker<T>()
            where T : class, PrismRag.Abstractions.Documents.IChunker => this;

        public IPluginBuilder AddEnricher<T>()
            where T : class, PrismRag.Abstractions.Documents.IChunkEnricher => this;

        public IPluginBuilder AddKnowledgeCompiler<T>()
            where T : class, PrismRag.Abstractions.Documents.IKnowledgeCompiler => this;

        public IPluginBuilder AddConnector<T>()
            where T : class, PrismRag.Abstractions.Connectors.IDataSourceConnector => this;

        public IPluginBuilder AddChannel<T>()
            where T : class, PrismRag.Abstractions.Channels.IChatChannel => this;

        public IPluginBuilder AddWebSearch<T>()
            where T : class, PrismRag.Abstractions.Retrieval.IWebSearchProvider => this;

        public IPluginBuilder AddTextAnalyzer<T>()
            where T : class, PrismRag.Abstractions.Documents.ITextAnalyzer => this;

        public IPluginBuilder AddRetrievalStep<T>()
            where T : class, PrismRag.Abstractions.Retrieval.IRetrievalStep => this;

        public IPluginBuilder AddFusionStrategy<T>()
            where T : class, PrismRag.Abstractions.Retrieval.IFusionStrategy => this;

        public IPluginBuilder AddHealthCheck<T>(string name)
            where T : class, Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck => this;
    }
}
