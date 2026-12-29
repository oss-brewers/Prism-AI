using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Planes;

namespace Prism.Studio.Publishing.Publication;

/// <summary>Pass 7 of validation, for a context layer (T10.2; L03, sections 3.1 and 3.2): the only pass that calls out. The templates the layer
/// compiles to are sent to its binding's Prism-RAG (<see cref="IContextPlane.ValidateTemplatesAsync"/>), and the binding's strategies are read from
/// its catalogue; the canvas library then maps Prism-RAG's findings to the nodes they came from (<c>CNV-701</c>) and checks the strategies' datasets
/// (<c>CNV-702</c>) and availability (<c>CNV-703</c>). Warnings in a draft, errors at publication, and not run before a test.</summary>
/// <param name="plane">The context plane.</param>
/// <param name="compiler">The templates of a layer: the context compiler (T10.3), or <see cref="NoContextTemplates"/>, which validates nothing with
/// Prism-RAG.</param>
public sealed class ContextPassSeven(IContextPlane plane, IContextTemplateCompiler compiler) : IContextLayerCheck
{
    /// <summary>True when the deployment has a context plane: Prism-RAG can be asked.</summary>
    public bool Installed => plane.IsAvailable;

    /// <summary>The context plane, which the publication's step 7 and an activation call.</summary>
    internal IContextPlane Plane => plane;

    /// <summary>Lands Prism-RAG's refusal of a template at publication (T10.4) on the nodes it came from, as pass 7 lands its validation's findings
    /// (<c>CNV-701</c>): each of the refusal's fields is a finding by its pointer <c>/templates/{index}…</c>.</summary>
    public static IReadOnlyList<Finding> Land(CanvasDocument document, NodeCatalogue nodes, Error rejection, IReadOnlyList<TemplateOrigin> origins)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(rejection);
        var template = rejection.Details.GetValueOrDefault("name") ?? string.Empty;
        var findings = rejection.Fields.Select(f => new Finding(f.Code, FindingSeverity.Error, null, f.Field, "context.template.finding")
        {
            Arguments = new Dictionary<string, string>(StringComparer.Ordinal) { ["template"] = template, ["message"] = f.Message },
        }).ToList();
        var context = new ContextValidation { TemplateFindings = findings, Origins = origins };
        return [.. new CanvasValidator().Validate(document, new ValidationContext { Nodes = nodes, Stage = PublicationStage.Publish, Context = context }, ValidationPasses.Context)
            .Findings.Where(f => f.Code == "CNV-701")];
    }

    /// <summary>What Prism-RAG says of a context layer, for the validator's pass 7; null when the pass does not run: not a context layer, no
    /// binding, no context plane, a test, or, in a draft, a Prism-RAG that cannot be reached.</summary>
    /// <exception cref="PlaneException">At publication, the binding is unknown or its Prism-RAG cannot be reached.</exception>
    public async ValueTask<ContextValidation?> PrepareAsync(Principal by, CanvasDocument document, PublicationStage stage, CancellationToken ct, string? design = null)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(document);
        if (document.Kind != CanvasKind.Context || stage == PublicationStage.Test || !plane.IsAvailable || Binding(document) is not { } binding)
        {
            return null;
        }

        try
        {
            var catalogue = await plane.GetCatalogueAsync(by, binding, ct);
            var compiled = design is null ? compiler.Compile(document) : compiler.Compile(document, design);
            var findings = compiled.Templates.Count == 0 ? [] : await plane.ValidateTemplatesAsync(by, binding, compiled.Templates, ct);
            return new ContextValidation
            {
                TemplateFindings = findings,
                Origins = compiled.Origins,
                Strategies = catalogue.Strategies.GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Unavailable, StringComparer.Ordinal),
            };
        }
        catch (PlaneException) when (stage == PublicationStage.Draft)
        {
            return null;
        }
    }

    /// <summary>Pass 7's findings for a context layer, at a stage: empty when the pass does not run.</summary>
    public async ValueTask<IReadOnlyList<Finding>> ValidateAsync(Principal by, CanvasDocument document, NodeCatalogue nodes, PublicationStage stage, CancellationToken ct,
        string? design = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (await PrepareAsync(by, document, stage, ct, design) is not { } context)
        {
            return [];
        }

        return new CanvasValidator().Validate(document, new ValidationContext { Nodes = nodes, Stage = stage, Context = context }, ValidationPasses.Context).Findings;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Finding>> CheckAsync(Principal by, CanvasDocument document, string design, NodeCatalogue nodes, PublicationStage stage, CancellationToken ct) =>
        ValidateAsync(by, document, nodes, stage, ct, design);

    private static string? Binding(CanvasDocument document) =>
        document.Settings.ValueKind == JsonValueKind.Object && document.Settings.TryGetProperty("binding", out var binding) && binding.ValueKind == JsonValueKind.String
        && binding.GetString() is { Length: > 0 } name
            ? name
            : null;
}
