using System.Collections.Frozen;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Catalogue;
using Prism.Studio.Design;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Resolution;

/// <summary>What a resolution is for (L04, sections 7.1, 8 and 9).</summary>
public enum ResolutionMode
{
    /// <summary>A publication: a design resolves to its latest version.</summary>
    Publish = 0,

    /// <summary>A release: a design the release is about to publish resolves to the version it is about to get.</summary>
    Release = 1,

    /// <summary>A test publication of a draft: as a publication.</summary>
    Test = 2,

    /// <summary>A test with the builder's other drafts: a design resolves to a test publication of its draft.</summary>
    TestWithDrafts = 3,
}

/// <summary>Where a document is resolved: its solution, the mode, and what the mode brings.</summary>
/// <param name="Mode">What the resolution is for.</param>
/// <param name="Solution">The slug of the document's solution, whose designs it names.</param>
public sealed record ResolutionScope(ResolutionMode Mode, string Solution)
{
    /// <summary>For a release: the designs it is about to publish, by slug, at the versions they are about to get.</summary>
    public IReadOnlyDictionary<string, ResolvedDesign> Release { get; init; } = FrozenDictionary<string, ResolvedDesign>.Empty;

    /// <summary>For a test with the builder's other drafts: publishes a design's draft as a test and answers it (T6.6).</summary>
    public Func<string, CancellationToken, Task<Lookup<ResolvedDesign>>>? TestDraft { get; init; }
}

/// <summary>A document resolved: everything it names as values for the compiler, and the pins a version records.</summary>
/// <param name="References">What the compiler reads.</param>
/// <param name="Pins">What the version is built from.</param>
public sealed record ResolutionResult(ResolvedReferences References, Pins Pins);

/// <summary>A name that did not resolve: what accepted it, the name, why, and where the document names it.</summary>
/// <param name="Kind">What the field accepts, such as <c>catalogue:tool</c>.</param>
/// <param name="Name">The name.</param>
/// <param name="Reason"><c>missing</c>, <c>not_permitted</c>, <c>unpublished</c>, <c>tools_changed</c>, <c>not_installed</c> or <c>unknown_model</c>.</param>
/// <param name="Pointer">The value's JSON Pointer in the document.</param>
public sealed record Unresolved(string Kind, string Name, string Reason, string Pointer);

/// <summary>Resolves what a document names (T6.4; L04, section 8). It walks every field whose schema has <c>x-accepts</c>, looks each value up once,
/// and answers the values a compiler reads with the pins a version records; or the names that did not resolve, each with why. A skill comes with the
/// files of its version, which a context layer sends to Prism-RAG (T10.3); a skill of Prism-RAG's own that a context layer names is not looked up
/// (<see cref="AcceptedValues"/>). A context layer named as a reference resolves to its binding and the identities of its live version, for a test to
/// its latest published one (T10.4); without a context plane it is <c>studio.context.not_installed</c>. A context layer's own model targets are
/// Prism-RAG's, judged by its validation (pass 7), not looked up in Studio's model plane.</summary>
public sealed class ReferenceResolver(IDesignReader designs, ICatalogueReader catalogue, IWorkspaceContext workspace, IEnumerable<IModelPlane> models,
    IEnumerable<IContextPlane>? context = null)
{
    private readonly IDesignReader _designs = designs;
    private readonly ICatalogueReader _catalogue = catalogue;
    private readonly IWorkspaceContext _workspace = workspace;
    private readonly IModelPlane? _models = models.FirstOrDefault();
    private readonly bool _contextInstalled = context?.Any(c => c.IsAvailable) ?? false;

    /// <summary>Resolves a document in a scope.</summary>
    public async Task<Result<ResolutionResult>> ResolveAsync(CanvasDocument document, NodeCatalogue nodes, ResolutionScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(scope);
        var run = new Run(this, scope, document.Kind == CanvasKind.Context);
        foreach (var value in AcceptedValues.Of(document, nodes))
        {
            await run.ResolveAsync(value, ct);
        }

        if (run.Failures.Count > 0)
        {
            return Refusal(run.Failures);
        }

        return await run.FinishAsync(ct);
    }

    private static Error Refusal(List<Unresolved> failures)
    {
        var first = failures.FirstOrDefault(f => f.Reason == "not_installed") ?? failures.FirstOrDefault(f => f.Reason == "tools_changed") ?? failures[0];
        var code = first.Reason switch
        {
            "not_installed" => StudioErrors.ContextNotInstalled,
            "tools_changed" => StudioErrors.McpToolsChanged,
            _ => StudioErrors.PublishUnresolved,
        };
        var error = StudioErrors.Create(code, Message(first));
        return error with
        {
            Fields = [.. failures.Select(f => new FieldError(f.Pointer, f.Reason, Message(f)))],
            Details = new Dictionary<string, string> { ["kind"] = first.Kind, ["name"] = first.Name, ["reason"] = first.Reason },
        };
    }

    private static string Message(Unresolved failure)
    {
        var what = What(failure.Kind);
        return failure.Reason switch
        {
            "missing" => $"The {what} '{failure.Name}' does not exist.",
            "not_permitted" => $"You may not use the {what} '{failure.Name}'.",
            "unpublished" => $"The {what} '{failure.Name}' has no version: publish it first, or publish both in a release.",
            "tools_changed" => $"The MCP server '{failure.Name}' offers tools other than those accepted: an administrator accepts its list again.",
            "not_installed" => $"The {what} '{failure.Name}' needs Prism-RAG, which this deployment does not have.",
            "unknown_model" => $"The model '{failure.Name}' is not one the workspace has.",
            _ => $"The {what} '{failure.Name}' does not resolve.",
        };
    }

    private static string What(string kind) => kind switch
    {
        "catalogue:tool" => "tool",
        "catalogue:mcp-server" => "MCP server",
        "catalogue:skill" => "skill",
        "catalogue:prompt" => "prompt",
        "catalogue:guardrail" => "guardrail",
        "catalogue:sandbox" => "sandbox profile",
        "catalogue:context" or "design:context" => "context layer",
        "credential" => "credential",
        _ when kind.StartsWith("model", StringComparison.Ordinal) => "model",
        _ => "design",
    };

    /// <summary>One resolution: each name looked up once, the values and pins gathered, the failures listed.</summary>
    private sealed class Run(ReferenceResolver owner, ResolutionScope scope, bool contextLayer)
    {
        private readonly Dictionary<string, ResolvedContextLayer> _layers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _layerVersions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> _seen = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ResolvedDesign> _designs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ToolPlan> _tools = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ResolvedMcpServer> _mcp = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SkillPlan> _skills = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<SkillFile>> _skillFiles = new(StringComparer.Ordinal);
        private readonly HashSet<string> _scripted = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ResolvedPrompt> _prompts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, GuardrailPlan> _guardrails = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SandboxPlan> _sandboxes = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _models = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _credentials = new(StringComparer.Ordinal);

        public List<Unresolved> Failures { get; } = [];

        public async Task ResolveAsync(AcceptedValue value, CancellationToken ct)
        {
            var kind = value.Accepts.Kind == "catalogue" || value.Accepts.Kind == "design" ? $"{value.Accepts.Kind}:{string.Join(',', value.Accepts.Arguments)}" : value.Accepts.Kind;
            var key = $"{Family(value.Accepts)}\n{value.Value}";
            if (!_seen.TryGetValue(key, out var reason))
            {
                reason = await LookUpAsync(value.Accepts, value.Value, ct);
                _seen[key] = reason;
            }

            if (reason is not null)
            {
                Failures.Add(new Unresolved(kind, value.Value, reason, value.Pointer));
            }
        }

        public async Task<Result<ResolutionResult>> FinishAsync(CancellationToken ct)
        {
            var required = await owner._catalogue.RequiredGuardrailsAsync(ct);
            var references = new ResolvedReferences
            {
                Designs = _designs.ToFrozenDictionary(StringComparer.Ordinal),
                Tools = _tools.ToFrozenDictionary(StringComparer.Ordinal),
                McpServers = _mcp.ToFrozenDictionary(StringComparer.Ordinal),
                Skills = _skills.ToFrozenDictionary(StringComparer.Ordinal),
                SkillFiles = _skillFiles.ToFrozenDictionary(StringComparer.Ordinal),
                SkillsWithScripts = _scripted.ToFrozenSet(StringComparer.Ordinal),
                Prompts = _prompts.ToFrozenDictionary(StringComparer.Ordinal),
                Guardrails = _guardrails.ToFrozenDictionary(StringComparer.Ordinal),
                RequiredGuardrails = required,
                Sandboxes = _sandboxes.ToFrozenDictionary(StringComparer.Ordinal),
                ContextLayers = _layers.ToFrozenDictionary(StringComparer.Ordinal),
            };
            var pins = new Pins
            {
                Designs = Sorted(_designs, d => d.Version),
                Tools = Sorted(_tools, t => t.Hash),
                McpServers = Sorted(_mcp, m => m.AcceptedHash),
                Skills = Sorted(_skills, s => s.Version),
                Prompts = Sorted(_prompts, p => p.Version),
                Guardrails = Sorted(_guardrails, g => g.Hash),
                RequiredGuardrails = [.. required.Select(g => g.Hash)],
                Sandboxes = Sorted(_sandboxes, s => s.Hash),
                ContextLayers = Sorted(_layerVersions, n => n),
                Models = [.. _models],
                Credentials = [.. _credentials],
            };
            return new ResolutionResult(references, pins);
        }

        private static string Family(AcceptsSpec accepts) => accepts.Kind switch
        {
            "design" when accepts.Arguments is ["context"] => "context",
            "catalogue" when accepts.Arguments is ["context"] => "context",
            "catalogue" => "catalogue:" + string.Join(',', accepts.Arguments),
            "model" => "model",
            _ => accepts.Kind,
        };

        private static SortedDictionary<string, TValue> Sorted<TItem, TValue>(Dictionary<string, TItem> items, Func<TItem, TValue> pin) =>
            new(items.ToDictionary(p => p.Key, p => pin(p.Value), StringComparer.Ordinal), StringComparer.Ordinal);

        private async Task<string?> LookUpAsync(AcceptsSpec accepts, string name, CancellationToken ct)
        {
            switch (Family(accepts))
            {
                case "context":
                    return owner._contextInstalled ? await ContextLayerAsync(name, ct) : "not_installed";
                case "design":
                    return await DesignAsync(name, ct);
                case "catalogue:tool":
                    return Keep(await owner._catalogue.FindToolAsync(name, ct), tool => _tools[name] = tool);
                case "catalogue:mcp-server":
                    var server = await owner._catalogue.FindMcpServerAsync(name, ct);
                    if (server.Value is { } found && found.AcceptedHash != found.CurrentHash)
                    {
                        return "tools_changed";
                    }

                    return Keep(server, s => _mcp[name] = new ResolvedMcpServer(s.Slug, s.AcceptedHash) { Tools = s.Tools });
                case "catalogue:skill":
                    return Keep(await owner._catalogue.FindSkillAsync(name, null, ct), skill =>
                    {
                        _skills[name] = skill.Plan;
                        _skillFiles[name] = skill.Files;
                        if (skill.HasScripts)
                        {
                            _scripted.Add(name);
                        }
                    });
                case "catalogue:prompt":
                    return Keep(await owner._catalogue.FindPromptAsync(name, null, ct), prompt => _prompts[name] = new ResolvedPrompt(prompt.Slug, prompt.Version, prompt.Text));
                case "catalogue:guardrail":
                    return Keep(await owner._catalogue.FindGuardrailAsync(name, ct), guardrail => _guardrails[name] = guardrail);
                case "catalogue:sandbox":
                    return Keep(await owner._catalogue.FindSandboxAsync(name, ct), sandbox => _sandboxes[name] = sandbox);
                case "model":
                    if (!contextLayer && owner._models is { } plane && await plane.ResolveAsync(owner._workspace.RequirePrincipal(), name, ct) is null)
                    {
                        return "unknown_model";
                    }

                    _models.Add(name);
                    return null;
                case "credential":
                    if (!await owner._catalogue.CredentialExistsAsync(name, ct))
                    {
                        return "missing";
                    }

                    _credentials.Add(name);
                    return null;
                default:
                    return null;
            }
        }

        private async Task<string?> DesignAsync(string slug, CancellationToken ct)
        {
            if (scope.Release.TryGetValue(slug, out var releasing))
            {
                _designs[slug] = releasing;
                return null;
            }

            if (scope.Mode == ResolutionMode.TestWithDrafts && scope.TestDraft is { } test)
            {
                return Keep(await test(slug, ct), design => _designs[slug] = design);
            }

            return Keep(await owner._designs.LatestAsync(scope.Solution, slug, ct), version => _designs[slug] = Design(version));
        }

        // A layer at its live version; a test, which runs what the builder is trying, at its latest when it has no live version (L04, section 8).
        private async Task<string?> ContextLayerAsync(string slug, CancellationToken ct)
        {
            var found = await owner._designs.ContextLayerAsync(scope.Solution, slug, scope.Mode is ResolutionMode.Test or ResolutionMode.TestWithDrafts, ct);
            if (found.Value is { } version && Publication.ContextArtefacts.Read(version.Artefacts) is null)
            {
                return "unpublished";
            }

            return Keep(found, version =>
            {
                _layers[slug] = Publication.ContextArtefacts.Read(version.Artefacts)!.Resolved(slug);
                _layerVersions[slug] = version.Number;
            });
        }

        private static ResolvedDesign Design(DesignVersionInfo version) =>
            new(version.Slug, Enum.GetValues<CanvasKind>().First(k => CanvasSchema.Name(k) == version.Kind), version.Number)
            {
                Artefacts = version.Artefacts,
                AgentPlan = version.EntryAgentPlan is { } bytes ? AgentPlanReader.Read(bytes.Span) : null,
                Description = version.Description,
            };

        private static string? Keep<T>(Lookup<T> lookup, Action<T> keep)
            where T : class
        {
            switch (lookup.State)
            {
                case LookupState.Found:
                    keep(lookup.Value!);
                    return null;
                case LookupState.NotPermitted:
                    return "not_permitted";
                case LookupState.Unpublished:
                    return "unpublished";
                default:
                    return "missing";
            }
        }
    }
}
