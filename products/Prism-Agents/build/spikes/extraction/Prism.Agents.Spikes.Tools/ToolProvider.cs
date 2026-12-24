using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;
using ToolDescriptor = Prism.Agents.Tools.ToolDescriptor;

// Lifted from Prism-RAG src/BuildingBlocks/PrismRag.Abstractions.Agents/Tools.cs (IAgentToolProvider, ToolActivationContext), as design 06
// section 1 renames them. What changed, and why, is marked "Spike:".
namespace Prism.Agents.Spikes.Tools;

/// <summary>
/// What the runtime hands a tool provider when an agent's tools are made: who the run is for, how the tool was configured, and guarded
/// means to reach the outside world. A tool never builds its own HTTP client and never reads a secret store.
/// </summary>
public abstract class ToolActivationContext
{
    /// <summary>The tenant the run belongs to.</summary>
    // Spike: WorkspaceId Workspace became TenantId Tenant (design 01 section 11, "What every moved part needs").
    public abstract TenantId Tenant { get; }

    /// <summary>The run, when the tools are created for one.</summary>
    // Spike: Prism-RAG's RunId (a Guid) became WP-0.3's RunId.
    public abstract RunId? Run { get; }

    /// <summary>The user the run acts for, when there is one.</summary>
    // Spike: Prism-RAG's UserId (a Guid) became WP-0.3's UserId (the identity provider's subject).
    public abstract UserId? User { get; }

    /// <summary>The settings of the tool on this agent, as its settings schema describes them.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>An HTTP client that refuses private and link-local addresses and applies the runtime's limits.</summary>
    public abstract HttpClient HttpClient { get; }

    // Spike: "ICodeSandbox? Sandbox" is left behind. Prism-RAG hands a tool the operator's one sandbox; in Prism-Agents a code tool asks
    // SandboxPolicyEvaluator.AcquireAsync for a sandbox of its tenant and session (WP-6.1, WP-6.8), so the context carries none.

    /// <summary>Returns the credential of the given kind that was resolved for this tool, or null when none was set.</summary>
    public abstract ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken);

    /// <summary>A service of the activation; null when the runtime offers none of the type.</summary>
    public virtual object? GetService(Type serviceType) => null;
}

/// <summary>
/// Provides tools to agents. The tools are <see cref="AITool"/> instances, so anything the ecosystem produces, the tools of an MCP server
/// included, plugs in unchanged.
/// </summary>
// Spike: IAgentToolProvider renamed IToolProvider (design 06 section 1). Describe() returns WP-1.1's ToolDescriptor, which has a risk class
// and no settings schema, in place of Prism-RAG's, which had HasSideEffects, RequiresApprovalByDefault and a JsonSchemaDocument of settings.
public interface IToolProvider
{
    /// <summary>Describes the tools without creating them.</summary>
    IReadOnlyList<ToolDescriptor> Describe();

    /// <summary>Creates the tools for one activation of an agent.</summary>
    ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken);
}
