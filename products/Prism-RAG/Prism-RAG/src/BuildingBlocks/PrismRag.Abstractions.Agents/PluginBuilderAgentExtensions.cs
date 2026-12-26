using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Abstractions.Agents;

/// <summary>
/// The registrations of the ports that mention Agent Framework types. They live here, and not on
/// <see cref="IPluginBuilder"/>, so that a plugin that has nothing to do with agents never loads the framework.
/// </summary>
public static class PluginBuilderAgentExtensions
{
    /// <summary>Adds a tool provider to the catalogue. Adding the same type twice has no further effect.</summary>
    public static IPluginBuilder AddToolProvider<T>(this IPluginBuilder builder)
        where T : class, IAgentToolProvider
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentToolProvider, T>());
        return builder;
    }

    /// <summary>Adds a workflow node factory to the catalogue. Adding the same type twice has no further effect.</summary>
    public static IPluginBuilder AddNodeFactory<T>(this IPluginBuilder builder)
        where T : class, IWorkflowNodeFactory
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, T>());
        return builder;
    }

    /// <summary>
    /// Registers a workflow host under a provider key. The setting <c>Prism:Rag:Plugins:WorkflowHost:Provider</c> selects
    /// the one that <see cref="IWorkflowHost"/> resolves to.
    /// </summary>
    public static IPluginBuilder AddWorkflowHost<T>(this IPluginBuilder builder, string key)
        where T : class, IWorkflowHost
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddProvider<IWorkflowHost, T>(PortId.WorkflowHost, key);
    }

    /// <summary>Adds a context provider factory to the catalogue. Adding the same type twice has no further effect.</summary>
    public static IPluginBuilder AddContextProviderFactory<T>(this IPluginBuilder builder)
        where T : class, IContextProviderFactory
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IContextProviderFactory, T>());
        return builder;
    }
}
