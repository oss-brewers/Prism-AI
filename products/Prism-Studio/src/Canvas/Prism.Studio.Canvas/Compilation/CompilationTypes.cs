using System.Collections.Frozen;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>Whether a compilation is for a version or for a test run (L04, section 9).</summary>
public enum PublicationMode
{
    /// <summary>A version of the design.</summary>
    Publish = 0,

    /// <summary>A test publication of a draft: no version row, artefacts that expire.</summary>
    Test = 1,
}

/// <summary>A design of the solution as a compiler sees it: what it compiled to, at the version resolution pinned.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Version">Its version number.</param>
public sealed record ResolvedDesign(string Slug, CanvasKind Kind, int Version)
{
    /// <summary>What it compiled to; the first is its entry.</summary>
    public required IReadOnlyList<ArtefactRef> Artefacts { get; init; }

    /// <summary>For an agent (or a team that compiled to one), its plan, so that a delegate's risk and a pinned copy can be made.</summary>
    public AgentPlan? AgentPlan { get; init; }

    /// <summary>What it is for, for a delegate's description.</summary>
    public string? Description { get; init; }

    /// <summary>The entry artefact.</summary>
    public ArtefactRef Entry => Artefacts[0];
}

/// <summary>An MCP server as resolved: its accepted tools, their risks, and the hash of the accepted list.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="AcceptedHash">The hash of the tool list an administrator accepted.</param>
public sealed record ResolvedMcpServer(string Slug, string AcceptedHash)
{
    /// <summary>The accepted tools, by name, with their risk.</summary>
    public IReadOnlyDictionary<string, string> Tools { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>A prompt of the catalogue at its pinned version.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Version">Its version.</param>
/// <param name="Text">Its text.</param>
public sealed record ResolvedPrompt(string Slug, int Version, string Text);

/// <summary>A context layer as resolved (T10.3): its binding, its retrieval template's pinned identity, its datasets and memories.</summary>
/// <param name="Slug">The design's slug.</param>
/// <param name="Binding">The context binding.</param>
public sealed record ResolvedContextLayer(string Slug, string Binding)
{
    /// <summary>The retrieval template's pinned identity.</summary>
    public string? Retrieval { get; init; }

    /// <summary>The datasets the layer reads.</summary>
    public IReadOnlyList<string> Datasets { get; init; } = [];

    /// <summary>The layer's memories, by name.</summary>
    public IReadOnlyList<string> Memories { get; init; } = [];
}

/// <summary>Everything a document names, looked up once by the resolver (L04, sections 1 and 8). A compiler reads nothing else.</summary>
public sealed record ResolvedReferences
{
    /// <summary>The designs, by slug.</summary>
    public IReadOnlyDictionary<string, ResolvedDesign> Designs { get; init; } = FrozenDictionary<string, ResolvedDesign>.Empty;

    /// <summary>The tools, by slug.</summary>
    public IReadOnlyDictionary<string, ToolPlan> Tools { get; init; } = FrozenDictionary<string, ToolPlan>.Empty;

    /// <summary>The MCP servers, by slug.</summary>
    public IReadOnlyDictionary<string, ResolvedMcpServer> McpServers { get; init; } = FrozenDictionary<string, ResolvedMcpServer>.Empty;

    /// <summary>The skills, by slug, at their pinned version.</summary>
    public IReadOnlyDictionary<string, SkillPlan> Skills { get; init; } = FrozenDictionary<string, SkillPlan>.Empty;

    /// <summary>The files of each skill's pinned version, by slug, from Studio's store: what a context layer sends to Prism-RAG with the skill
    /// (T10.3). A skill without an entry is sent with no file.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<SkillFile>> SkillFiles { get; init; } = FrozenDictionary<string, IReadOnlyList<SkillFile>>.Empty;

    /// <summary>The skills with scripts, by slug (<c>CNV-507</c>).</summary>
    public IReadOnlySet<string> SkillsWithScripts { get; init; } = FrozenSet<string>.Empty;

    /// <summary>The prompts, by slug.</summary>
    public IReadOnlyDictionary<string, ResolvedPrompt> Prompts { get; init; } = FrozenDictionary<string, ResolvedPrompt>.Empty;

    /// <summary>The guardrail choices, by slug.</summary>
    public IReadOnlyDictionary<string, GuardrailPlan> Guardrails { get; init; } = FrozenDictionary<string, GuardrailPlan>.Empty;

    /// <summary>The guardrails the workspace requires on every agent.</summary>
    public IReadOnlyList<GuardrailPlan> RequiredGuardrails { get; init; } = [];

    /// <summary>The sandbox profiles, by slug.</summary>
    public IReadOnlyDictionary<string, SandboxPlan> Sandboxes { get; init; } = FrozenDictionary<string, SandboxPlan>.Empty;

    /// <summary>The context layers, by the design's slug.</summary>
    public IReadOnlyDictionary<string, ResolvedContextLayer> ContextLayers { get; init; } = FrozenDictionary<string, ResolvedContextLayer>.Empty;
}

/// <summary>What a compiler is given (L04, section 1).</summary>
public sealed record CompilationInput
{
    /// <summary>The workspace, whose slug is part of an agent artefact's version.</summary>
    public required WorkspaceId Workspace { get; init; }

    /// <summary>The solution's slug.</summary>
    public required string SolutionSlug { get; init; }

    /// <summary>The design's slug.</summary>
    public required string DesignSlug { get; init; }

    /// <summary>The document, validated.</summary>
    public required CanvasDocument Document { get; init; }

    /// <summary>The document's hash.</summary>
    public required string DocumentHash { get; init; }

    /// <summary>What it names, resolved.</summary>
    public required ResolvedReferences References { get; init; }

    /// <summary>The node types.</summary>
    public required NodeCatalogue Nodes { get; init; }

    /// <summary>A version or a test.</summary>
    public required PublicationMode Mode { get; init; }

    /// <summary>The number this publication will get; null for a test.</summary>
    public int? VersionNumber { get; init; }
}

/// <summary>An artefact a compilation gives: its reference, its schema and its canonical bytes, exactly what is hashed and stored.</summary>
/// <param name="Ref">The reference.</param>
/// <param name="Schema">The plan's schema, such as <c>prism.studio/agent/1</c>.</param>
/// <param name="Content">The canonical bytes.</param>
public sealed record CompiledArtefact(ArtefactRef Ref, string Schema, ReadOnlyMemory<byte> Content)
{
    /// <summary>The plan, for an agent; the next compiler reads it rather than the bytes.</summary>
    public AgentPlan? AgentPlan { get; init; }

    /// <summary>The plan, for a workflow.</summary>
    public FlowPlan? FlowPlan { get; init; }
}

/// <summary>What a compiler gives: the artefacts, the entry among them, and the findings only the whole plan shows.</summary>
/// <param name="Artefacts">The artefacts, the entry first.</param>
/// <param name="Findings">The findings; a compilation with an error gives no artefact that may be published.</param>
public sealed record CompilationResult(IReadOnlyList<CompiledArtefact> Artefacts, IReadOnlyList<Finding> Findings)
{
    /// <summary>For a context layer, which compiles to no artefact: its plan and where its templates came from (T10.3).</summary>
    public ContextCompilation? Context { get; init; }

    /// <summary>The entry artefact, when there is one.</summary>
    public CompiledArtefact? Entry => Artefacts.Count > 0 ? Artefacts[0] : null;

    /// <summary>True when a finding is an error.</summary>
    public bool HasErrors => Findings.Any(f => f.Severity == FindingSeverity.Error);
}

/// <summary>Turns a design of one kind into plans (L04). A compiler is a pure function of its input.</summary>
public interface IDesignCompiler
{
    /// <summary>The kind it compiles.</summary>
    CanvasKind Kind { get; }

    /// <summary>Compiles. A reference the input does not hold is a defect of the resolver: <see cref="InvalidOperationException"/>.</summary>
    CompilationResult Compile(CompilationInput input);
}
