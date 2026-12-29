using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes;

/// <summary>What an extension package adds of node types (STU-EXT-1; L01, section 8; T12.2): a type with its descriptor and its executor. The
/// descriptor joins the node catalogue, so that the type is in the palette and the validator knows it, and the factory joins the runtime's, so that
/// a flow that holds it builds. The design part and the runtime read the same registration.</summary>
public static class NodePlugins
{
    /// <summary>Adds a node type: its factory, which carries its descriptor.</summary>
    /// <typeparam name="T">The factory.</typeparam>
    public static StudioPluginBuilder AddNode<T>(this StudioPluginBuilder builder)
        where T : class, IDescribedNodeFactory
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<T>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, T>(sp => sp.GetRequiredService<T>()));
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<INodeDescriptorSource, DescribedNodes<T>>());
        return builder;
    }

    /// <summary>Adds the compiler of a container type, whose factory <see cref="AddNode{T}"/> adds.</summary>
    /// <typeparam name="T">The compiler.</typeparam>
    public static StudioPluginBuilder AddContainer<T>(this StudioPluginBuilder builder)
        where T : class, IContainerNodeCompiler
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IContainerNodeCompiler, T>());
        return builder;
    }

    /// <summary>The descriptor of one extension's type, as the catalogue reads descriptors.</summary>
    private sealed class DescribedNodes<T>(T factory) : INodeDescriptorSource
        where T : class, IDescribedNodeFactory
    {
        public IReadOnlyList<NodeDescriptor> Describe() => [factory.Descriptor];
    }
}
