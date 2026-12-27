using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Application;

/// <summary>What validation found, the resolved document with its references pinned, its identity and what it pinned.</summary>
/// <param name="Findings">The findings, with pointers into the document as the author wrote it.</param>
/// <param name="Resolved">The resolved document, when it could be resolved.</param>
/// <param name="Identity">Its identity, when it has no error.</param>
/// <param name="Refs">What it pinned: templates, skills, functions, plugins and models.</param>
internal sealed record ValidationReport(IReadOnlyList<TemplateFinding> Findings, JsonObject? Resolved, string? Identity, JsonObject Refs);

/// <summary>
/// One rule of the validation (L04, section 5): its code, its pass, the kinds it applies to. A rule reads the resolved
/// document and reports findings with pointers into it; the validator maps them back to the author's form.
/// </summary>
internal interface ITemplateRule
{
    /// <summary>The rule's code, <c>TPL-nnn</c>.</summary>
    string Code { get; }

    /// <summary>The pass it belongs to, 3 to 7; passes 1 and 2 are the form and the resolution.</summary>
    int Pass { get; }

    /// <summary>Whether it applies to a kind.</summary>
    bool AppliesTo(TemplateKind kind);

    /// <summary>Checks the document.</summary>
    ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken);
}

/// <summary>What a rule sees: the kind, the stage, the resolved document, and where to put findings and pins.</summary>
internal sealed class RuleContext(TemplateKind kind, string? name, ValidationStage stage, JsonObject resolved, JsonObject refs)
{
    private readonly List<TemplateFinding> _findings = [];

    public TemplateKind Kind { get; } = kind;

    /// <summary>The template's own name, when it has one.</summary>
    public string? Name { get; } = name;

    public ValidationStage Stage { get; } = stage;

    /// <summary>The resolved document. The reference rules write the pinned forms into it at the publish stage.</summary>
    public JsonObject Resolved { get; } = resolved;

    /// <summary>What the document pinned, by kind of reference.</summary>
    public JsonObject Refs { get; } = refs;

    public IReadOnlyList<TemplateFinding> Findings => _findings;

    public bool IsPublish => Stage == ValidationStage.Publish;

    public void Error(string code, string pointer, string message, string? fix = null) => _findings.Add(TemplateChecks.Error(code, pointer, message, fix));

    public void Warning(string code, string pointer, string message, string? fix = null) => _findings.Add(TemplateChecks.Warning(code, pointer, message, fix));

    /// <summary>An error at the publish stage; a warning in a draft, where what is missing may be added later.</summary>
    public void ErrorWhenPublishing(string code, string pointer, string message, string? fix = null)
    {
        if (IsPublish)
        {
            Error(code, pointer, message, fix);
        }
        else
        {
            Warning(code, pointer, message, fix);
        }
    }

    /// <summary>Records a pin under its kind of reference, once.</summary>
    public void Pin(string kind, string pinned)
    {
        var list = (JsonArray)Refs[kind]!;
        if (!list.Any(entry => entry?.GetValue<string>() == pinned))
        {
            list.Add(pinned);
        }
    }
}

/// <summary>
/// The template validator (L04, section 5; work package C4.3): pass 1, the form; pass 2, the resolution of <c>extends</c>;
/// then the rules of passes 3 to 7, each a class with its code. A draft is validated and stored whatever is found;
/// publication refuses on any error.
/// </summary>
internal sealed class TemplateValidator(ITemplateResolver resolver, IEnumerable<ITemplateRule> rules)
{
    private readonly IReadOnlyList<ITemplateRule> _rules = [.. rules.OrderBy(rule => rule.Pass).ThenBy(rule => rule.Code, StringComparer.Ordinal)];

    /// <summary>The rules, for the tests that hold one test to each code.</summary>
    public IReadOnlyList<ITemplateRule> Rules => _rules;

    /// <summary>Validates a document. <paramref name="name"/> is the name a route gives, or null to check the document's own.</summary>
    public async Task<ValidationReport> ValidateAsync(TemplateKind kind, string? name, JsonObject source, ValidationStage stage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var refs = TemplateService.EmptyRefsNode();
        var head = new TemplateDocument(source);
        var findings = TemplateChecks.Form(kind, name ?? head.Name, source, checkName: name is not null || head.Name is not null);
        if (findings.Any(finding => finding.Severity == FindingSeverity.Error))
        {
            return new ValidationReport(findings, null, null, refs);
        }

        var (resolved, resolution) = await ResolveAsync(kind, source, refs, stage == ValidationStage.Publish, cancellationToken).ConfigureAwait(false);
        findings.AddRange(resolution);
        if (resolved is null)
        {
            return new ValidationReport(findings, null, null, refs);
        }

        if ((name ?? head.Name) is { } own)
        {
            resolved["name"] = own;
        }

        var context = new RuleContext(kind, name ?? head.Name, stage, resolved, refs);
        foreach (var rule in _rules.Where(rule => rule.AppliesTo(kind)))
        {
            await rule.CheckAsync(context, cancellationToken).ConfigureAwait(false);
        }

        // A finding in the merged form points at the author's member, or at /extends when the fault was inherited.
        findings.AddRange(context.Findings.Select(finding => finding with { Pointer = TemplateMerge.MapPointer(source, finding.Pointer) }));
        var identity = findings.Any(finding => finding.Severity == FindingSeverity.Error) ? null : TemplateCanonical.Identity(resolved);
        return new ValidationReport(findings, resolved, identity, refs);
    }

    /// <summary>
    /// Resolves a document as written (L04, section 3): its parent merged in and the parent's reference pinned. The checks
    /// of pass 2 (<c>TPL-201</c> to <c>TPL-203</c>) are findings; in a draft an unresolvable parent is a warning.
    /// </summary>
    private async Task<(JsonObject? Resolved, List<TemplateFinding> Findings)> ResolveAsync(TemplateKind kind, JsonObject source, JsonObject refs, bool forNewPin, CancellationToken cancellationToken)
    {
        var own = (JsonObject)source.DeepClone();
        var head = new TemplateDocument(source);
        if (head.Extends is not { } extends)
        {
            return (own, []);
        }

        own.Remove("extends");
        if (!TemplateReference.TryParse(extends, out var parentReference))
        {
            return (null, [TemplateChecks.Error("TPL-201", "/extends", $"'{extends}' is not a template reference.", "Write name, name@3, name@sha256:<hash> or builtin/name@1.")]);
        }

        if (!parentReference.IsBuiltIn && head.Name is { } self && parentReference.Name == self)
        {
            return (null, [TemplateChecks.Error("TPL-203", "/extends", "A template cannot extend itself.")]);
        }

        var parent = await resolver.ResolveAsync(kind, extends, forNewPin, cancellationToken).ConfigureAwait(false);
        if (parent.IsFailure)
        {
            foreach (var other in TemplateKinds.All.Where(other => other != kind))
            {
                if ((await resolver.ResolveAsync(other, extends, forNewPin: false, cancellationToken).ConfigureAwait(false)).IsSuccess)
                {
                    return (null, [TemplateChecks.Error("TPL-202", "/extends", $"'{extends}' is a template of the kind '{other.ToWire()}', not '{kind.ToWire()}'.")]);
                }
            }

            var message = parent.Error.Code == TemplateErrorCodes.Retired ? $"'{extends}' is retired and cannot be extended anew." : $"'{extends}' names no published template of this kind that you can read.";
            var finding = forNewPin ? TemplateChecks.Error("TPL-201", "/extends", message) : TemplateChecks.Warning("TPL-201", "/extends", message, "Publish the parent first, or name a built-in template.");
            return (null, [finding]);
        }

        var resolvedParent = (JsonObject)JsonNode.Parse(parent.Value.Document.GetRawText())!;
        var merged = TemplateMerge.Merge(kind, resolvedParent, own);
        ((JsonArray)refs["templates"]!).Add(parentReference.PinnedTo(parent.Value.Identity).ToString());
        return (merged, []);
    }
}
