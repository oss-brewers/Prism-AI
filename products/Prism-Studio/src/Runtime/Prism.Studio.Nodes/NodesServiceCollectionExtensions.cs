using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;

namespace Prism.Studio.Nodes;

/// <summary>Registers the node pack (T7.1): the node types in final form and the container compilers, the registry of types with their built-in
/// descriptors, and the wiring. Delay, wait-event and subflow (T7.3) wait through what a runtime host registers (<see cref="INodeTimers"/>,
/// <see cref="ISubflowLauncher"/>), and await-response asks a person (T7.4); agent and approval are the runtime pack's, over Prism-Agents and as a
/// gate of Prism AI Workflow. Model, categorize, HTTP, code and documents (T7.5) have their effects through what a runtime host registers
/// (<see cref="INodeModels"/>, <see cref="INodeHttp"/>, <see cref="INodeSandbox"/>, <see cref="IRunBlobStore"/>), and tool is the runtime pack's.
/// The context nodes (T10.6) are <c>Prism.Studio.Nodes.Context</c>'s, added only where the deployment has a context layer: without it a flow that
/// holds one does not build in this host.</summary>
public static class NodesServiceCollectionExtensions
{
    /// <summary>Adds the node pack.</summary>
    public static IServiceCollection AddStudioNodes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        IWorkflowNodeFactory[] factories =
        [
            new BeginNodeFactory(), new MessageNodeFactory(), new SwitchNodeFactory(), new TextNodeFactory(), new VariableAssignerNodeFactory(),
            new VariableAggregatorNodeFactory(), new DataOperationsNodeFactory(), new ListOperationsNodeFactory(), new LoopNodeFactory(),
            new IterationNodeFactory(), new ParallelNodeFactory(), new DelayNodeFactory(), new WaitEventNodeFactory(), new SubflowNodeFactory(), new AwaitResponseNodeFactory(), new ModelNodeFactory(), new CategorizeNodeFactory(),
            new HttpRequestNodeFactory(), new CodeNodeFactory(), new DocumentGeneratorNodeFactory(),
        ];
        foreach (var factory in factories)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory>(factory));
        }

        IContainerNodeCompiler[] containers = [new LoopContainerCompiler(), new IterationContainerCompiler(), new ParallelContainerCompiler()];
        foreach (var container in containers)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IContainerNodeCompiler>(container));
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<INodeDescriptorSource>(BuiltInNodes.Instance));
        services.TryAddSingleton(sp => new NodeFactories(sp.GetServices<IWorkflowNodeFactory>(), sp.GetServices<IContainerNodeCompiler>(),
            NodeCatalogue.From(sp.GetServices<INodeDescriptorSource>())));
        services.TryAddSingleton<FlowWiring>();
        return services;
    }
}
