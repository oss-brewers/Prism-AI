namespace Prism.Agents;

/// <summary>The default limits of a run, under <c>Prism:Agents:Limits</c>, and the deployment's ceiling for each, under
/// <c>Prism:Agents:Limits:Ceiling</c> (design 04, section 6; AGT-4). A tenant may lower a ceiling, an agent and a request may set their own
/// values, and nothing may exceed the ceiling above it.</summary>
public sealed class LimitsOptions : RunLimitsOptions
{
    /// <summary>The deployment's ceiling for every limit. Its defaults are well above the default limits: 200 steps, 2,000,000 tokens,
    /// no cost ceiling, 1 hour of active time, 64 tool calls in a step, 16 at once, 5 levels, 32 agents, 10 repeated calls, 5 repairs.</summary>
    public RunLimitsOptions Ceiling { get; set; } = new()
    {
        MaxSteps = 200,
        MaxTokens = 2_000_000,
        MaxCost = null,
        MaxActiveTime = TimeSpan.FromHours(1),
        MaxToolCallsPerStep = 64,
        MaxParallelToolCalls = 16,
        MaxDepth = 5,
        MaxAgents = 32,
        RepeatedCallLimit = 10,
        MaxOutputRepairs = 5,
    };
}
