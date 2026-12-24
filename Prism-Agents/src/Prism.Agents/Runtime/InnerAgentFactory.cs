using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Models;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Builds the framework's agent for a step (design 04, section 5.2): a <see cref="ChatClientAgent"/> over the model chain of WP-1.4,
/// given as is (<c>UseProvidedChatClientAsIs</c>), so that the chain's one function-invoking client is the only one (probe B3); the agent's
/// instructions and tools; and the parameters in effect written onto the options. History is stored once per step by the step commit, so the
/// agent persists none per service call.</summary>
/// <remarks>The history comes from <c>StoredChatHistoryProvider</c> over the session store (WP-5.1), and each context provider of the
/// definition is given wrapped in its journal (WP-5.3), so that a replayed step does not ask it again. Structured output joins with WP-1.11.</remarks>
internal static class InnerAgentFactory
{
    /// <summary>The options of the step's model call: the instructions, the tools, and the parameters mapped for the models of the route.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="parameters">The parameters in effect.</param>
    /// <param name="route">The models the step could be answered from; none for a replayed step, which reaches no model.</param>
    /// <param name="logger">Where a dropped parameter is reported.</param>
    /// <returns>The options.</returns>
    public static ChatOptions Options(AgentDefinition agent, ModelParameters parameters, IReadOnlyList<ModelDescriptor> route, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var options = new ChatOptions { Instructions = agent.Instructions };
        if (agent.Tools.Count > 0)
        {
            options.Tools = [.. agent.Tools.Select(t => (AITool)t.Function)];
        }

        var (mapped, warnings) = ModelParameterMapper.Map(parameters, options, route);
        foreach (var warning in warnings)
        {
            logger.LogWarning("Agent {Agent}: {Warning}", agent.Name, warning);
        }

        return mapped;
    }

    /// <summary>The agent of the step.</summary>
    /// <param name="chain">The model chain; its outermost client is given to the agent as is.</param>
    /// <param name="agent">The agent's definition.</param>
    /// <param name="options">The options of the step's model call.</param>
    /// <param name="loggers">The host's loggers, where there are any.</param>
    /// <param name="services">The host's services.</param>
    /// <param name="history">The history provider over the session store (WP-5.1); the framework's in-memory one when null.</param>
    /// <param name="contextProviders">The agent's context providers, each wrapped in its journal (WP-5.3); none when null.</param>
    /// <returns>The framework's agent.</returns>
    public static ChatClientAgent Create(ModelChain chain, AgentDefinition agent, ChatOptions options, ILoggerFactory? loggers, IServiceProvider services,
        ChatHistoryProvider? history = null, IReadOnlyList<AIContextProvider>? contextProviders = null)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(agent);
        var agentOptions = new ChatClientAgentOptions
        {
            Name = agent.Name,
            Description = agent.Description,
            UseProvidedChatClientAsIs = true,
            ChatOptions = options,
            RequirePerServiceCallChatHistoryPersistence = false,
        };
        if (history is not null)
        {
            agentOptions.ChatHistoryProvider = history;
        }

        if (contextProviders is { Count: > 0 })
        {
            agentOptions.AIContextProviders = [.. contextProviders];
        }

        return new ChatClientAgent(chain.Client, agentOptions, loggers, services);
    }
}
