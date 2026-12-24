using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Declarative;
using Prism.Agents.Definition;
using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>Registers declarative agents (design 04, section 2.3; EXT-4), and the tools and context providers they may name.</summary>
public static class DeclarativeAgentsBuilderExtensions
{
    /// <summary>Adds the agents declared under <c>Prism:Agents:Agents</c> as a definition source, after the sources added before it, and checks
    /// every declared agent when the host starts: a definition that is not valid, or that names a tool or a context provider code did not
    /// register, stops the start with every error and its configuration key.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddDeclarativeAgents(this PrismAgentsBuilder builder, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(sp => new ConfigurationAgentDefinitionSource(configuration ?? sp.GetRequiredService<IConfiguration>(), sp));
        if (!builder.Services.Any(d => d.ServiceType == typeof(IAgentDefinitionSource) && d.ImplementationFactory?.Method.DeclaringType == typeof(DeclarativeAgentsBuilderExtensions)))
        {
            builder.Services.AddSingleton<IAgentDefinitionSource>(Source);
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, DeclarativeAgentsStartupCheck>());
        return builder;
    }

    /// <summary>Registers a tool that declared agents may name, by its function's name, with its risk class (TOOL-6).</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="function">The tool.</param>
    /// <param name="risk">Its risk class.</param>
    /// <param name="configure">Its options: timeout, retries, result limit.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddNamedTool(this PrismAgentsBuilder builder, AIFunction function, ToolRisk risk, Action<ToolOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(function);
        builder.Services.AddSingleton(new NamedTool(function, risk, configure));
        return builder;
    }

    /// <summary>Registers a context provider that declared agents may name.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="name">The name configuration uses.</param>
    /// <param name="factory">Makes the provider from the host's services, for each definition that names it.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddNamedContextProvider(this PrismAgentsBuilder builder, string name, Func<IServiceProvider, AIContextProvider> factory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        builder.Services.AddSingleton(new NamedContextProvider(name, factory));
        return builder;
    }

    private static IAgentDefinitionSource Source(IServiceProvider services) => services.GetRequiredService<ConfigurationAgentDefinitionSource>();
}
