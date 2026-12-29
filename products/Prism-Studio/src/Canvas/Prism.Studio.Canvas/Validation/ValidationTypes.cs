using System.Collections.Frozen;
using System.Text.Json;
using Prism.Studio.Canvas.Nodes;

namespace Prism.Studio.Canvas.Validation;

/// <summary>What a document is validated for: the severity of passes 6 and 7 depends on it (L03, section 3.2).</summary>
public enum PublicationStage
{
    /// <summary>A draft, as it is edited.</summary>
    Draft = 0,

    /// <summary>Before a test run.</summary>
    Test = 1,

    /// <summary>Inside a publication.</summary>
    Publish = 2,
}

/// <summary>The passes to run (L03, section 3.1).</summary>
[Flags]
public enum ValidationPasses
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Pass 1: the document.</summary>
    Document = 1,

    /// <summary>Pass 2: the structure of its kind.</summary>
    Structure = 2,

    /// <summary>Pass 3: each node's configuration.</summary>
    Configuration = 4,

    /// <summary>Pass 4: references.</summary>
    References = 8,

    /// <summary>Pass 5: what the solution and the catalogue hold.</summary>
    Solution = 16,

    /// <summary>Pass 6: the policy in force.</summary>
    Policy = 32,

    /// <summary>Pass 7: a context layer against its bound Prism-RAG (T10.2). It runs only with <see cref="ValidationContext.Context"/>, which the
    /// Publishing module fills by calling Prism-RAG, and never before a test run (L03, section 3.2).</summary>
    Context = 64,

    /// <summary>Passes 1 to 4, which the client runs as well.</summary>
    ClientSide = Document | Structure | Configuration | References,

    /// <summary>Passes 1 to 6, and pass 7 where its context is given.</summary>
    All = ClientSide | Solution | Policy | Context,
}

/// <summary>What a rule is: its code, pass, default severity, the kinds it applies to (none for all), and whether the client implements it too.</summary>
/// <param name="Code">The stable code, <c>CNV-nnn</c>.</param>
/// <param name="Pass">Its pass, 1 to 7.</param>
/// <param name="Severity">Its severity, before the stage changes it.</param>
/// <param name="ClientSide">True when the client's validator implements it, under the same code.</param>
public sealed record RuleInfo(string Code, int Pass, FindingSeverity Severity, bool ClientSide)
{
    /// <summary>The kinds it applies to; empty for every kind.</summary>
    public IReadOnlyList<CanvasKind> Kinds { get; init; } = [];

    /// <summary>The key of its message: <c>rule.cnvNNN</c>.</summary>
    public string MessageKey => "rule." + Code.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>The key of how to fix it: <c>fix.cnvNNN</c>.</summary>
    public string FixKey => "fix." + Code.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
}

/// <summary>One rule of validation (L03, section 3).</summary>
public interface ICanvasRule
{
    /// <summary>What it is.</summary>
    RuleInfo Info { get; }

    /// <summary>Adds its findings to the context.</summary>
    void Check(RuleContext context);
}

/// <summary>A design of the solution, as pass 5 sees it.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind">Its kind.</param>
public sealed record SolutionDesign(string Slug, CanvasKind Kind)
{
    /// <summary>True when it has a published version.</summary>
    public bool Published { get; init; }

    /// <summary>True when the builder may read it.</summary>
    public bool Readable { get; init; } = true;

    /// <summary>The slugs of the designs its document names.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>A context layer's binding, when it is one.</summary>
    public string? Binding { get; init; }
}

/// <summary>The designs of the solution (plain data, filled by the Design module).</summary>
public sealed record SolutionIndex
{
    /// <summary>The slug of the design being validated, for cycles (<c>CNV-502</c>); null for a document not yet saved.</summary>
    public string? Current { get; init; }

    /// <summary>The designs, by slug.</summary>
    public IReadOnlyDictionary<string, SolutionDesign> Designs { get; init; } = FrozenDictionary<string, SolutionDesign>.Empty;

    /// <summary>The designs published with this one, in one release (<c>CNV-509</c>).</summary>
    public IReadOnlySet<string> Release { get; init; } = FrozenSet<string>.Empty;

    /// <summary>True when an app of kind <c>api</c> serves the design being validated, whose callers cannot answer a person's question
    /// (<c>CNV-511</c>).</summary>
    public bool ServedByApi { get; init; }
}

/// <summary>An item of the workspace's catalogue, as passes 5 and 6 see it.</summary>
/// <param name="Kind">One of <c>tool</c>, <c>mcp-server</c>, <c>skill</c>, <c>prompt</c>, <c>guardrail</c>, <c>sandbox</c>, <c>context</c>.</param>
/// <param name="Slug">Its slug.</param>
public sealed record CatalogueItem(string Kind, string Slug)
{
    /// <summary>True when the builder may use it.</summary>
    public bool Usable { get; init; } = true;

    /// <summary>The versions it has (skills, prompts).</summary>
    public IReadOnlyList<string> Versions { get; init; } = [];

    /// <summary>The names the model sees: a tool's name, an MCP server's tools.</summary>
    public IReadOnlyList<string> ModelNames { get; init; } = [];

    /// <summary>A tool's risk.</summary>
    public string? Risk { get; init; }

    /// <summary>The host it addresses: an HTTP tool's, an MCP server's.</summary>
    public string? Host { get; init; }

    /// <summary>The kind of credential a tool needs, if any.</summary>
    public string? Credential { get; init; }

    /// <summary>The credential a tool reads when its node names none (T8.2).</summary>
    public string? DefaultCredential { get; init; }

    /// <summary>True for a skill with scripts, which needs a sandbox (<c>CNV-507</c>).</summary>
    public bool HasScripts { get; init; }

    /// <summary>A sandbox profile's isolation.</summary>
    public string? Isolation { get; init; }

    /// <summary>A sandbox profile's limits.</summary>
    public JsonElement Limits { get; init; }
}

/// <summary>The workspace's catalogue (plain data, filled by the Design module; nearly empty until T8).</summary>
public sealed record CatalogueIndex
{
    /// <summary>The items, by kind and slug.</summary>
    public IReadOnlyList<CatalogueItem> Items { get; init; } = [];

    /// <summary>The names of the workspace's secrets and credentials, with the kind of each credential.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The kinds the index holds in full, <c>secret</c> among them for <see cref="Secrets"/>; null for every kind. An item of a kind
    /// not held in full is not judged missing (<c>CNV-503</c>, <c>CNV-508</c>): the catalogue's kinds arrive one package at a time (T8).</summary>
    public IReadOnlySet<string>? Kinds { get; init; }

    /// <summary>Whether the index holds a kind in full.</summary>
    public bool Holds(string kind) => Kinds is null || Kinds.Contains(kind);

    /// <summary>An item, or null.</summary>
    public CatalogueItem? Find(string kind, string slug) => Items.FirstOrDefault(i => i.Kind == kind && i.Slug == slug);
}

/// <summary>Everything validation needs from outside (L03, section 3). The library does no I/O.</summary>
public sealed record ValidationContext
{
    /// <summary>The node types, by kind.</summary>
    public required NodeCatalogue Nodes { get; init; }

    /// <summary>The solution's designs; pass 5's design rules run only with it.</summary>
    public SolutionIndex? Solution { get; init; }

    /// <summary>The workspace's catalogue; pass 5's catalogue rules and pass 6 run only with it.</summary>
    public CatalogueIndex? Catalogue { get; init; }

    /// <summary>The policy in force; pass 6 runs only with it.</summary>
    public IPolicyJudge? Policy { get; init; }

    /// <summary>What the deployment has (<c>CNV-302</c>, an error).</summary>
    public IReadOnlySet<string> Capabilities { get; init; } = FrozenSet<string>.Empty;

    /// <summary>What the workspace may use (<c>CNV-302</c>, a warning in a draft); null for the deployment's.</summary>
    public IReadOnlySet<string>? WorkspaceCapabilities { get; init; }

    /// <summary>What the document is validated for.</summary>
    public PublicationStage Stage { get; init; }

    /// <summary>False when the policy's <c>testsObeyPolicy</c> is false: pass 6 warns before a test run instead of refusing.</summary>
    public bool TestsObeyPolicy { get; init; } = true;

    /// <summary>The type versions the runtime pack supports, by type id (<c>CNV-306</c>); null to check none.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? SupportedTypeVersions { get; init; }

    /// <summary>The node types' own checks, by type id (<c>CNV-304</c>): <c>IWorkflowNodeFactory.Validate</c> from T7.1; each answers its faults' messages.</summary>
    public IReadOnlyDictionary<string, Func<CanvasNode, IReadOnlyList<string>>> NodeChecks { get; init; } =
        FrozenDictionary<string, Func<CanvasNode, IReadOnlyList<string>>>.Empty;

    /// <summary>What Prism-RAG said of a context layer, for pass 7; null runs no rule of pass 7.</summary>
    public ContextValidation? Context { get; init; }
}

/// <summary>Where a part of a compiled template came from: the template, a JSON Pointer into it, and the node and the pointer within the node
/// (such as <c>/config/chunker</c>) that it was compiled from. The context compiler writes them beside its templates (T10.3); pass 7 maps
/// Prism-RAG's findings back through them (<c>CNV-701</c>).</summary>
/// <param name="Template">The template's index in the list sent to Prism-RAG.</param>
/// <param name="TemplatePointer">A JSON Pointer into the template; empty for the whole template.</param>
/// <param name="NodeId">The node.</param>
/// <param name="NodePointer">A JSON Pointer into the node, empty for the node itself.</param>
public sealed record TemplateOrigin(int Template, string TemplatePointer, string NodeId, string NodePointer = "");

/// <summary>What pass 7 judges a context layer by (L03, section 3.1; T10.2): plain data, filled by the Publishing module, which is the one that
/// calls Prism-RAG. The library maps and checks; it does no I/O.</summary>
public sealed record ContextValidation
{
    /// <summary>Prism-RAG's findings on the templates the layer compiles to, each with a pointer <c>/templates/{index}{pointer}</c>, as the
    /// context plane answers them.</summary>
    public IReadOnlyList<Finding> TemplateFindings { get; init; } = [];

    /// <summary>Where the templates' parts came from.</summary>
    public IReadOnlyList<TemplateOrigin> Origins { get; init; } = [];

    /// <summary>The retrieval strategies the bound deployment has, by id, each with why it cannot run there or null when it can; null when
    /// they are not known, which checks none (<c>CNV-703</c>).</summary>
    public IReadOnlyDictionary<string, string?>? Strategies { get; init; }
}

/// <summary>The findings of one validation, in their order: pass, node id, pointer, code.</summary>
/// <param name="Findings">The findings.</param>
public sealed record ValidationReport(IReadOnlyList<Finding> Findings)
{
    /// <summary>True when a finding is an error.</summary>
    public bool HasErrors => Findings.Any(f => f.Severity == FindingSeverity.Error);

    /// <summary>The hash of the document the findings are for; null when it could not be read.</summary>
    public string? DocumentHash { get; init; }
}
