using Microsoft.Agents.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;

namespace Prism.Agents.Framework;

/// <summary>Governs an Agent Framework agent that already exists with Prism-Agents' run controls, with one call (design 04, section 3.2; PLT-9):
/// <c>existing.AsBuilder().UsePrismAgents(services, o =&gt; o.Name = "legacy-helper").Build(services)</c>.</summary>
public static class PrismAgentBuilderExtensions
{
    /// <summary>Adds the run controls of Prism-Agents to the agent being built, without changing its definition: the tenant, admission under
    /// the quota on concurrent runs, the run record, the time limit, cancellation and the journal for any agent; for a
    /// <see cref="ChatClientAgent"/>, the tool controls and the step limit, through the framework's function-invocation middleware. What cannot
    /// be governed for an agent that is not a <see cref="ChatClientAgent"/> (the step limit and the tool controls: there is no chat client and no
    /// function invocation to reach) is refused when the agent is built, with the reason. Its own middleware is kept: the controls wrap it.</summary>
    /// <param name="builder">The builder of the agent.</param>
    /// <param name="services">The host's services, with Prism-Agents added.</param>
    /// <param name="configure">How to govern it, such as the name its runs are recorded under.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="AgentConfigurationException">At <c>Build</c>: a control the options ask for cannot be applied to the agent.</exception>
    public static AIAgentBuilder UsePrismAgents(this AIAgentBuilder builder, IServiceProvider services, Action<GovernedAgentOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(services);
        var options = new GovernedAgentOptions();
        configure?.Invoke(options);
        return builder.Use((inner, _) => Govern(inner, services, options));
    }

    private static GovernedAgent Govern(AIAgent inner, IServiceProvider services, GovernedAgentOptions options)
    {
        var errors = new List<ConfigurationError>();
        var chatClient = inner.GetService<ChatClientAgent>() is not null;
        if (!chatClient && options.MaxSteps is not null)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, nameof(GovernedAgentOptions.MaxSteps),
                $"The agent is a {inner.GetType().Name}, not a ChatClientAgent: it has no chat client whose model calls could be counted, so a step limit cannot be applied.",
                "Remove MaxSteps; the time limit, cancellation, the quota on concurrent runs and the journal still apply. Define the agent with AddAgent for every control."));
        }

        if (!chatClient && options.ToolRisks.Count > 0)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, nameof(GovernedAgentOptions.ToolRisks),
                $"The agent is a {inner.GetType().Name}, not a ChatClientAgent: its tools are not invoked by the framework's function invocation, so the tool policy, a call's timeout and its record cannot be applied.",
                "Remove ToolRisks, or govern a ChatClientAgent. Define the agent with AddAgent for every control."));
        }

        if ((options.Name ?? inner.Name) is not { Length: > 0 })
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, nameof(GovernedAgentOptions.Name), "The agent has no name to record its runs under.", "Set GovernedAgentOptions.Name."));
        }

        if (options.ToolTimeout <= TimeSpan.Zero)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, nameof(GovernedAgentOptions.ToolTimeout), "The timeout is not positive.", "Set it above zero."));
        }

        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        _ = services.GetRequiredService<IRunStore>();
        var governed = chatClient ? inner.AsBuilder().Use(GovernedAgent.InvokeAsync).Build(services) : inner;
        return new GovernedAgent(governed, services, options, chatClient);
    }
}
