using Microsoft.Extensions.AI;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Agents;

/// <summary>What the toolset of one agentic retrieval is made for (design document 06, section 14.1).</summary>
/// <param name="Datasets">The datasets the tools read, as the user may read them.</param>
/// <param name="Sources">The run's citation registry: every passage a tool returns is registered here and cited by its number.</param>
public sealed record AgenticToolsetRequest(IReadOnlyList<DatasetId> Datasets, RunSourceCollector Sources)
{
    /// <summary>The documents the tools are confined to; null for every document of the datasets.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }

    /// <summary>Whether the datasets have compiled artifacts, which the navigation tools read.</summary>
    public bool HasArtifacts { get; init; }

    /// <summary>The web search tool, given only when web search is enabled for the turn.</summary>
    public AITool? WebSearch { get; init; }

    /// <summary>The handles the tools show documents by, which progress reads names from.</summary>
    public AgenticHandles Handles { get; init; } = new();
}

/// <summary>Makes the tools of an agentic retrieval: those the search store and the datasets allow.</summary>
public interface IAgenticToolsetBuilder
{
    /// <summary>The tools for one retrieval.</summary>
    Task<IReadOnlyList<AITool>> BuildAsync(AgenticToolsetRequest request, CancellationToken cancellationToken);
}

/// <summary>Tools that navigate compiled artifacts (WP-7.7); offered only when the datasets have artifacts.</summary>
public interface IAgenticNavigationTools
{
    /// <summary>The navigation tools for one retrieval.</summary>
    IReadOnlyList<AITool> Create(AgenticToolsetRequest request);
}
