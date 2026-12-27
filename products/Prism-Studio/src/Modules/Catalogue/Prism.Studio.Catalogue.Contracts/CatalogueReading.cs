using System.Collections.Frozen;
using Prism.Studio.Plans;

namespace Prism.Studio.Catalogue;

/// <summary>An MCP server as the resolver needs it: the hash of the tool list an administrator accepted, the hash of the list the server has now,
/// and the accepted tools with their risk.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="AcceptedHash">The hash of the accepted tool list.</param>
/// <param name="CurrentHash">The hash of the list the server offers now.</param>
public sealed record McpServerEntry(string Slug, string AcceptedHash, string CurrentHash)
{
    /// <summary>The accepted tools, by name, with their risk.</summary>
    public IReadOnlyDictionary<string, string> Tools { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>A skill at a version.</summary>
/// <param name="Plan">What the agent plan names.</param>
/// <param name="HasScripts">Whether the skill carries scripts, which need a sandbox (<c>CNV-507</c>).</param>
public sealed record SkillEntry(SkillPlan Plan, bool HasScripts);

/// <summary>A prompt at a version.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Version">The version's number.</param>
/// <param name="Text">Its text.</param>
public sealed record PromptEntry(string Slug, int Version, string Text);

/// <summary>Reads the catalogue for the resolver (T6.4; L04, section 8), as the caller sees it. Each item is answered as the plan that names it.</summary>
public interface ICatalogueReader
{
    /// <summary>A tool, with its descriptor, source and registration hash.</summary>
    ValueTask<Lookup<ToolPlan>> FindToolAsync(string slug, CancellationToken ct);

    /// <summary>An MCP server.</summary>
    ValueTask<Lookup<McpServerEntry>> FindMcpServerAsync(string slug, CancellationToken ct);

    /// <summary>A skill at the version named, or at its latest when none is.</summary>
    ValueTask<Lookup<SkillEntry>> FindSkillAsync(string slug, int? version, CancellationToken ct);

    /// <summary>A prompt at the version named, or at its latest when none is.</summary>
    ValueTask<Lookup<PromptEntry>> FindPromptAsync(string slug, int? version, CancellationToken ct);

    /// <summary>A guardrail choice, with its registration hash.</summary>
    ValueTask<Lookup<GuardrailPlan>> FindGuardrailAsync(string slug, CancellationToken ct);

    /// <summary>Every guardrail choice the workspace requires on every agent, in slug order.</summary>
    ValueTask<IReadOnlyList<GuardrailPlan>> RequiredGuardrailsAsync(CancellationToken ct);

    /// <summary>A sandbox profile, with its registration hash.</summary>
    ValueTask<Lookup<SandboxPlan>> FindSandboxAsync(string slug, CancellationToken ct);

    /// <summary>Whether a credential or a secret of this name exists in the workspace.</summary>
    ValueTask<bool> CredentialExistsAsync(string name, CancellationToken ct);
}
