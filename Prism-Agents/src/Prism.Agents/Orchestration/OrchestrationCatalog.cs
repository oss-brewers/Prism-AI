using Prism.Agents.Tools;

namespace Prism.Agents.Orchestration;

/// <summary>What the catalogue completes in an agent's delegation and handoff tools before the agent is hashed (design 04, sections 2.1, 10.2
/// and 10.3): a delegate whose risk class is not set takes the class of the most dangerous tool its agent has, its own delegates included; and
/// a handoff tool tells the model what its target does, from the target's description. Both come from the definitions the catalogue holds;
/// an agent it does not hold leaves a delegate destructive and a handoff without the target's description.</summary>
internal static class OrchestrationCatalog
{
    /// <summary>The definition with its delegation and handoff tools completed.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="agents">The definitions the catalogue holds, by name.</param>
    /// <returns>The definition, changed only where a tool was completed.</returns>
    public static AgentDefinition Resolve(AgentDefinition definition, IReadOnlyDictionary<string, AgentDefinition> agents)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(agents);
        if (definition.Delegates.Count == 0 && definition.Handoffs.Count == 0)
        {
            return definition;
        }

        var changed = false;
        var tools = definition.Tools.Select(tool =>
        {
            switch (tool.Function)
            {
                case DelegateFunction { Binding.Risk: null } d:
                    var risk = RiskOf(d.Binding.Agent, agents, new HashSet<string>(StringComparer.Ordinal) { definition.Name });
                    if (risk == tool.Descriptor.Risk)
                    {
                        return tool;
                    }

                    changed = true;
                    return tool with { Descriptor = tool.Descriptor with { Risk = risk } };
                case HandoffFunction h when agents.TryGetValue(h.Target, out var target) && !string.IsNullOrWhiteSpace(target.Description):
                    changed = true;
                    return OrchestrationTools.Handoff(h.Target, target.Description);
                default:
                    return tool;
            }
        }).ToList();
        return changed ? definition with { Tools = tools } : definition;
    }

    // The most dangerous class among an agent's tools, a delegate of its own whose class is not set counted by its agent's; an agent not held is
    // destructive, and an agent already on the path counts for nothing more.
    private static ToolRisk RiskOf(string agent, IReadOnlyDictionary<string, AgentDefinition> agents, HashSet<string> path)
    {
        if (!agents.TryGetValue(agent, out var definition))
        {
            return ToolRisk.Destructive;
        }

        if (!path.Add(agent))
        {
            return ToolRisk.ReadOnly;
        }

        var risk = ToolRisk.ReadOnly;
        foreach (var tool in definition.Tools)
        {
            var next = tool.Function is DelegateFunction { Binding.Risk: null } d ? RiskOf(d.Binding.Agent, agents, path) : tool.Descriptor.Risk;
            risk = next > risk ? next : risk;
        }

        path.Remove(agent);
        return risk;
    }
}
