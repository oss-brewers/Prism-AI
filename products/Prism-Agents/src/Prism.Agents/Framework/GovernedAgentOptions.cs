using Prism.Agents.Tools;

namespace Prism.Agents.Framework;

/// <summary>How <c>UsePrismAgents</c> governs an agent that already exists (design 04, section 3.2; PLT-9).</summary>
public sealed class GovernedAgentOptions
{
    /// <summary>The name its runs are recorded under; the agent's own name when null.</summary>
    public string? Name { get; set; }

    /// <summary>The most rounds of tool calls in a run, below the deployment's ceiling: the round that reaches it runs its calls, and the loop then
    /// asks the model no more, and the run ends with <c>run.step_limit</c>. A <c>ChatClientAgent</c> only; the deployment's default when null.</summary>
    public int? MaxSteps { get; set; }

    /// <summary>The most time a run takes, below the deployment's ceiling; the deployment's default when null.</summary>
    public TimeSpan? TimeLimit { get; set; }

    /// <summary>The risk class of each tool the agent may call, by name (TOOL-6): a call to a tool not named here is denied, as is one the
    /// tenant's tool policy does not permit. Setting any makes the tool controls required, which only a <c>ChatClientAgent</c> can have.</summary>
    public IDictionary<string, ToolRisk> ToolRisks { get; } = new Dictionary<string, ToolRisk>(StringComparer.Ordinal);

    /// <summary>How long one tool call may take before it is answered as timed out. Default: 60 seconds.</summary>
    public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(60);
}
