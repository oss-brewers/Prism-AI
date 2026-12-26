using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace PrismRag.AI.Agents;

/// <summary>How a model generates for an agent; a value left out is the provider's own default.</summary>
/// <param name="Temperature">From 0 to 2.</param>
/// <param name="TopP">From 0 to 1.</param>
/// <param name="PresencePenalty">From −2 to 2.</param>
/// <param name="FrequencyPenalty">From −2 to 2.</param>
/// <param name="MaxOutputTokens">The most tokens of an answer.</param>
public sealed record AgentGeneration(float? Temperature = null, float? TopP = null, float? PresencePenalty = null, float? FrequencyPenalty = null, int? MaxOutputTokens = null);

/// <summary>
/// What an agent is, as a module describes it (design document 04, section 3.1): its instructions, how its model
/// generates, its tools, the providers that give it context and history, and the most rounds of tool calls it may make.
/// <see cref="AgentFactory"/> turns it into a framework agent, so that no module builds one itself.
/// </summary>
/// <param name="Name">Its name, which the traces carry.</param>
public sealed record AgentSpec(string Name)
{
    /// <summary>The most rounds of tool calls in one run when none is given.</summary>
    public const int DefaultMaximumIterations = 10;

    /// <summary>Its instructions, after the variables are substituted; none when a context provider gives them.</summary>
    public string? Instructions { get; init; }

    /// <summary>How its model generates.</summary>
    public AgentGeneration Generation { get; init; } = new();

    /// <summary>The tools it may call.</summary>
    public IReadOnlyList<AITool> Tools { get; init; } = [];

    /// <summary>The providers that give it context, which run in this order before each call.</summary>
    public IReadOnlyList<AIContextProvider> ContextProviders { get; init; } = [];

    /// <summary>Where its history comes from; none for an agent without one.</summary>
    public ChatHistoryProvider? History { get; init; }

    /// <summary>The most rounds of tool calls in one run.</summary>
    public int MaximumIterations { get; init; } = DefaultMaximumIterations;

    /// <summary>The shape its answers take, such as a JSON Schema (<see cref="StructuredOutputHandler"/>); the model's own when none is given.</summary>
    public ChatResponseFormat? ResponseFormat { get; init; }
}

/// <summary>
/// Builds framework agents from an <see cref="AgentSpec"/> (design document 04, section 3.1): the only place that calls
/// <c>AsAIAgent</c>. The model's client is wrapped to invoke tools at most <see cref="AgentSpec.MaximumIterations"/>
/// rounds, and the agent to trace each run under <see cref="TelemetrySource"/>.
/// </summary>
/// <param name="loggerFactory">Where the tool calls are logged; nowhere when none is given.</param>
public sealed class AgentFactory(ILoggerFactory? loggerFactory = null)
{
    /// <summary>The name of the activity source an agent's runs are traced under.</summary>
    public const string TelemetrySource = "Prism.Rag.Agents";

    /// <summary>Builds the agent of a spec over a model's chat client.</summary>
    public AIAgent Create(IChatClient client, AgentSpec spec)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentOutOfRangeException.ThrowIfLessThan(spec.MaximumIterations, 1, nameof(spec));
        var invoking = client.AsBuilder()
            .UseFunctionInvocation(loggerFactory, invoker => invoker.MaximumIterationsPerRequest = spec.MaximumIterations)
            .Build();
        var generation = spec.Generation;
        var agent = invoking.AsAIAgent(new ChatClientAgentOptions
        {
            Name = spec.Name,
            ChatOptions = new ChatOptions
            {
                Instructions = spec.Instructions,
                Temperature = generation.Temperature,
                TopP = generation.TopP,
                PresencePenalty = generation.PresencePenalty,
                FrequencyPenalty = generation.FrequencyPenalty,
                MaxOutputTokens = generation.MaxOutputTokens,
                Tools = spec.Tools.Count > 0 ? [.. spec.Tools] : null,
                ResponseFormat = spec.ResponseFormat,
            },
            AIContextProviders = spec.ContextProviders.Count > 0 ? [.. spec.ContextProviders] : null,
            ChatHistoryProvider = spec.History,

            // The client is already wrapped with the iteration cap; the agent must not wrap it again without one.
            UseProvidedChatClientAsIs = true,
        });
        return agent.AsBuilder().UseOpenTelemetry(TelemetrySource).Build();
    }
}
