using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Registers agents, definition sources and the tenant resolver on the builder of <c>AddPrismAgents</c> (design 04, section 2).</summary>
public static class PrismAgentsBuilderAgentExtensions
{
    /// <summary>Registers an agent written with the builder (AGT-1), and the agent as a keyed <c>AIAgent</c> of Agent Framework under its name. The builder starts from the deployment's default limits, and the definition
    /// is validated, hashed and versioned when the host starts; an invalid definition stops the start with every problem listed.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="name">The agent's name.</param>
    /// <param name="configure">The definition, such as <c>agent =&gt; agent.WithInstructions("…").UseModel("anthropic/claude-sonnet-5-5")</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddAgent(this PrismAgentsBuilder builder, string name, Action<AgentBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(configure);
        builder.Services.AddSingleton(new AgentRegistration(name, (_, defaults, ceiling) =>
        {
            var agent = new AgentBuilder(name, defaults);
            configure(agent);
            return agent.Collect(ceiling);
        }));
        return builder.AddFrameworkAgent(name);
    }

    /// <summary>Registers an agent's definition.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="definition">The definition.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddAgent(this PrismAgentsBuilder builder, AgentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return builder.AddAgent(_ => definition).AddFrameworkAgent(definition.Name);
    }

    /// <summary>Registers an agent whose definition is made from the host's services when the host starts.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="factory">Makes the definition.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddAgent(this PrismAgentsBuilder builder, Func<IServiceProvider, AgentDefinition> factory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(factory);
        builder.Services.AddSingleton(new AgentRegistration(null, (services, _, ceiling) =>
        {
            var definition = factory(services) ?? throw new InvalidOperationException("The factory of an agent returned no definition.");
            return (definition, AgentDefinitionValidator.Check(definition, ceiling));
        }));
        return builder;
    }

    // The agent as an Agent Framework agent, a keyed AIAgent under its name (design 04, section 3.1; PLT-1). An agent whose name is known only
    // when the host starts (a factory, a source) is made with new PrismAgent(services, name).
    private static PrismAgentsBuilder AddFrameworkAgent(this PrismAgentsBuilder builder, string name)
    {
        builder.Services.TryAddKeyedSingleton<Microsoft.Agents.AI.AIAgent>(name, (services, _) => new Framework.PrismAgent(services, name));
        return builder;
    }

    /// <summary>Adds a source of definitions that were not registered at start-up (design 04, section 2.2). Sources are asked in the order they
    /// were added.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="source">The source.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddAgentDefinitionSource(this PrismAgentsBuilder builder, IAgentDefinitionSource source)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);
        builder.Services.AddSingleton(source);
        return builder;
    }

    /// <summary>Registers a hook before and after every run of every agent of the deployment (design 04, section 8; AGT-9). The deployment's
    /// hooks run in registration order, before an agent's own.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddHook(this PrismAgentsBuilder builder, Hooks.IRunHook hook)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(hook);
        builder.Services.AddSingleton(hook);
        return builder;
    }

    /// <summary>Registers a hook before and after every model call of every agent of the deployment (design 04, section 8; AGT-9).</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddHook(this PrismAgentsBuilder builder, Hooks.IModelCallHook hook)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(hook);
        builder.Services.AddSingleton(hook);
        return builder;
    }

    /// <summary>Registers a hook before and after every tool call of every agent of the deployment (design 04, section 8; AGT-9).</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddHook(this PrismAgentsBuilder builder, Hooks.IToolCallHook hook)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(hook);
        builder.Services.AddSingleton(hook);
        return builder;
    }

    /// <summary>Uses the host's tenant resolver in place of the one the tenancy settings imply (design 09, section 1; TEN-2).</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="resolver">The resolver, such as <c>TenantResolvers.FromClaim("tenant_id")</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseTenantResolver(this PrismAgentsBuilder builder, ITenantResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(resolver);
        builder.Services.Replace(ServiceDescriptor.Singleton(resolver));
        return builder;
    }
}
