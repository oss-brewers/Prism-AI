using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;

namespace PrismRag.Compilation.Application;

/// <summary>One compiler of a compilation template: the kind of artifact it writes, the compiler, and its settings.</summary>
/// <param name="Kind">The artifact kind, as the compiler describes it.</param>
/// <param name="Compiler">The compiler.</param>
/// <param name="Settings">The entry's settings: everything but <c>compiler</c> and <c>scope</c>, such as <c>ontology</c>.</param>
internal sealed record CompilationEntry(string Kind, IKnowledgeCompiler Compiler, JsonElement Settings);

/// <summary>A compilation template version as compiling reads it (L04, section 1.4; C7.1).</summary>
/// <param name="TemplateVersion">The version, which the backlog and the runs record.</param>
/// <param name="Model">The template's <c>model</c>: the chat model the compilers call; the deployment's default when null.</param>
/// <param name="Entries">Its compilers that this host has, in the order of the artifact kinds.</param>
/// <param name="Warnings">A compiler the template names that this host does not have.</param>
internal sealed record CompilationTemplatePlan(Guid TemplateVersion, string? Model, IReadOnlyList<CompilationEntry> Entries, IReadOnlyList<StageWarning> Warnings)
{
    /// <summary>The template's compiler of a kind, if it has one.</summary>
    public CompilationEntry? Of(string kind) => Entries.FirstOrDefault(entry => string.Equals(entry.Kind, kind, StringComparison.Ordinal));
}

/// <summary>
/// Reads compilation templates for compiling: by the reference an ingestion template names, or by the version a backlog
/// item or a run recorded. Compilation template groups were replaced by these templates (C4.8, C7.1).
/// </summary>
internal sealed class CompilationTemplates(ITemplateResolver templates, CompilerRegistry registry)
{
    private static readonly HashSet<string> _entryKeys = new(StringComparer.Ordinal) { "compiler", "scope" };

    /// <summary>The plan of the template a reference names, as pinned.</summary>
    public async Task<Result<CompilationTemplatePlan>> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        var resolved = await templates.ResolveAsync(TemplateKind.Compilation, reference, forNewPin: false, cancellationToken).ConfigureAwait(false);
        return resolved.IsFailure ? resolved.Error : Plan(resolved.Value);
    }

    /// <summary>The plan of a template version.</summary>
    public async Task<Result<CompilationTemplatePlan>> GetAsync(Guid version, CancellationToken cancellationToken)
    {
        var resolved = await templates.GetAsync(new TemplateVersionId(version), cancellationToken).ConfigureAwait(false);
        return resolved.IsFailure ? resolved.Error : Plan(resolved.Value);
    }

    /// <summary>The plan of a resolved compilation template.</summary>
    public CompilationTemplatePlan Plan(ResolvedTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var document = JsonNode.Parse(template.Document.GetRawText()) as JsonObject ?? [];
        var model = document["model"] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
        var entries = new List<CompilationEntry>();
        var warnings = new List<StageWarning>();
        foreach (var entry in (document["compilers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = entry["compiler"] is JsonValue named && named.TryGetValue<string>(out var compilerId) ? compilerId : string.Empty;
            if (registry.FindById(id) is not { } compiler)
            {
                warnings.Add(new StageWarning("compilation.compiler_missing", $"No compiler '{id}' is installed; the template's entry was skipped."));
                continue;
            }

            var settings = new JsonObject();
            foreach (var (key, setting) in entry.Where(pair => !_entryKeys.Contains(pair.Key)))
            {
                settings[key] = setting?.DeepClone();
            }

            entries.Add(new CompilationEntry(compiler.Descriptor.ArtifactKind, compiler, JsonSerializer.SerializeToElement(settings)));
        }

        var order = ArtifactKinds.All.ToList();
        return new CompilationTemplatePlan(template.Id.Value, model, [.. entries.OrderBy(entry => order.IndexOf(entry.Kind))], warnings);
    }
}
