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
public sealed record SkillEntry(SkillPlan Plan, bool HasScripts)
{
    /// <summary>The version's files, in path order: what a context layer sends to Prism-RAG with the skill (T10.3).</summary>
    public IReadOnlyList<SkillFile> Files { get; init; } = [];
}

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

/// <summary>An item of the catalogue as validation's passes 5 and 6 see it (L03, section 3): plain data, which the Design module turns into the
/// canvas library's <c>CatalogueIndex</c>.</summary>
/// <param name="Kind"><c>tool</c>, <c>mcp-server</c>, <c>skill</c>, <c>prompt</c>, <c>guardrail</c> or <c>sandbox</c>.</param>
/// <param name="Slug">Its slug.</param>
public sealed record CatalogueListingItem(string Kind, string Slug)
{
    /// <summary>Whether the caller may use it: an enabled item shared with the caller.</summary>
    public bool Usable { get; init; } = true;

    /// <summary>The names the model sees: a tool's name.</summary>
    public IReadOnlyList<string> ModelNames { get; init; } = [];

    /// <summary>A tool's risk.</summary>
    public string? Risk { get; init; }

    /// <summary>The host an HTTP tool addresses.</summary>
    public string? Host { get; init; }

    /// <summary>The kind of credential a tool needs, if any.</summary>
    public string? CredentialKind { get; init; }

    /// <summary>The credential a tool reads when its node names none.</summary>
    public string? DefaultCredential { get; init; }

    /// <summary>The item's registration hash or version, which a publication pins.</summary>
    public string? Hash { get; init; }
}

/// <summary>The catalogue as validation sees it: the items of the kinds it lists in full, and the names of the workspace's credentials and
/// secrets with each one's kind.</summary>
public sealed record CatalogueListing
{
    /// <summary>The kinds this listing holds in full: an item of another kind is not judged missing (each package of T8 adds its kind).</summary>
    public IReadOnlySet<string> Kinds { get; init; } = FrozenSet<string>.Empty;

    /// <summary>The items.</summary>
    public IReadOnlyList<CatalogueListingItem> Items { get; init; } = [];

    /// <summary>The names of the credentials and secrets, with each one's kind.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>Lists the catalogue for validation (T8.2): what the caller may use, for <c>CNV-503</c>, <c>CNV-506</c> and <c>CNV-602</c>.</summary>
public interface ICatalogueIndexReader
{
    /// <summary>The catalogue as the caller sees it.</summary>
    ValueTask<CatalogueListing> ListAsync(CancellationToken ct);
}
