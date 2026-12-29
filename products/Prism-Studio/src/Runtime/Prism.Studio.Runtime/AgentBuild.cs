using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime;

/// <summary>A plan that cannot be built into a definition, with Studio's error (L05, section 3.1).</summary>
public sealed class AgentBuildException(Error error) : Exception(error?.Message)
{
    /// <summary>The error.</summary>
    public Error Error { get; } = error ?? throw new ArgumentNullException(nameof(error));
}

/// <summary>What a build knows beyond the plan: the workspace and the artefact.</summary>
/// <param name="Workspace">The workspace the agent is of.</param>
/// <param name="Artefact">The published artefact the plan is the content of.</param>
public sealed record AgentBuildContext(WorkspaceId Workspace, PublishedArtefact Artefact);

/// <summary>Adds to an agent what a package of the runtime knows about, such as context layers (L05, section 3.2).</summary>
public interface IAgentPlanContributor
{
    /// <summary>Whether the plan has something this contributor adds.</summary>
    bool Handles(AgentPlan plan);

    /// <summary>Adds it.</summary>
    ValueTask ApplyAsync(AgentPlan plan, AgentBuilder builder, AgentBuildContext context, CancellationToken ct);
}

/// <summary>Builds a definition from a published artefact of one plan schema.</summary>
public interface IAgentPlanBuilder
{
    /// <summary>The schema it builds, such as <c>prism.studio/agent/1</c>.</summary>
    string Schema { get; }

    /// <summary>Builds the definition.</summary>
    ValueTask<AgentDefinition> BuildAsync(PublishedArtefact artefact, CancellationToken ct);
}

/// <summary>The builders, by the schema of the plan they read.</summary>
public sealed class AgentPlanBuilders(IEnumerable<IAgentPlanBuilder> builders)
{
    private readonly Dictionary<string, IAgentPlanBuilder> _bySchema = builders.ToDictionary(b => b.Schema, StringComparer.Ordinal);

    /// <summary>The builder of a schema; null for a schema this runtime cannot build.</summary>
    public IAgentPlanBuilder? For(string schema) => _bySchema.GetValueOrDefault(schema);

    /// <summary>The schemas this runtime builds.</summary>
    public IReadOnlyCollection<string> Schemas => _bySchema.Keys;
}
