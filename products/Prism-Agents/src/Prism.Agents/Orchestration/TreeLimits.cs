using System.Globalization;
using Prism.Agents.Storage;

namespace Prism.Agents.Orchestration;

/// <summary>The finite shape of a tree (design 04, section 10.1; ORC-5): its depth and the number of agents in it, bounded by the
/// <see cref="RunLimits.MaxDepth"/> and <see cref="RunLimits.MaxAgents"/> of the root's limits. They are checked when a child would start, and
/// the call that would exceed one is answered with the error, as a result that the calling model reads; the parent goes on.</summary>
/// <remarks>The agents of a tree are its runs: the root and every child it starts, an agent that delegates to itself included, so that a
/// delegation to oneself is bounded by the depth and by the number alike.</remarks>
internal static class TreeLimits
{
    /// <summary>Checks a child that would start.</summary>
    /// <param name="root">The root's record, whose limits bound the tree.</param>
    /// <param name="child">The child's lineage.</param>
    /// <param name="runsInTree">The runs the tree has: the root and its descendants.</param>
    /// <returns>The error, <c>run.depth_limit</c> or <c>run.agent_limit</c>, or null when the child may start.</returns>
    public static AgentError? Check(RunRecord root, RunLineage child, int runsInTree)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(child);
        if (child.Depth > root.Limits.MaxDepth)
        {
            return AgentErrorCatalogue.Create(AgentErrorCodes.RunDepthLimit, string.Create(CultureInfo.InvariantCulture,
                $"The agent cannot be started: it would be at depth {child.Depth} of its tree, and the tree's root allows {root.Limits.MaxDepth} (MaxDepth). Finish the task without it."));
        }

        return runsInTree + 1 > root.Limits.MaxAgents
            ? AgentErrorCatalogue.Create(AgentErrorCodes.RunAgentLimit, string.Create(CultureInfo.InvariantCulture,
                $"The agent cannot be started: its tree has {runsInTree} agents, and the tree's root allows {root.Limits.MaxAgents} (MaxAgents). Finish the task without it."))
            : null;
    }
}
