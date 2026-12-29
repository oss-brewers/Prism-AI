using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Application;

/// <summary>
/// Applies a RAG profile to a dataset (L04, section 1.6; C5.10): the parameters are checked against the profile's schema and
/// substituted; each template the profile names whose values the parameters change becomes a tenant template that extends
/// it with those values, published (the same values give the same template, so applying twice publishes nothing new); the
/// compilation is given the profile's ontology and extraction, and each ingestion template names the compilation in
/// stages.compile, so that a dataset compiles what its profile builds; the dataset's ingestion pins are set to the
/// profile's ingestion templates, and the dataset records the profile and its retrieval template, which retrieval and
/// answers over it take when a request names neither a template nor a strategy. A dry run says all this and writes nothing.
/// </summary>
internal sealed class ProfileApplier(ITemplateResolver resolver, TemplateService templates, IEnumerable<ITemplateDatasets> datasets, ResolvedTemplateCache cache)
{
    /// <summary>The code of a profile's parameters or plan that are not valid.</summary>
    public const string Invalid = "profile.invalid";

    public async Task<Result<ProfileApplyResponse>> ApplyAsync(DatasetId dataset, ApplyProfileRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reference = Versioned(request.Profile ?? string.Empty);
        if (reference.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal) && !reference.Contains('@', StringComparison.Ordinal))
        {
            return Error.NotFound("template.not_found", $"There is no built-in profile '{reference}'; the catalogue lists them.");
        }

        var resolved = await resolver.ResolveAsync(TemplateKind.Profile, reference, forNewPin: true, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var profile = ProfileModel.From(JsonNode.Parse(resolved.Value.Document.GetRawText())!.AsObject());
        var plan = profile.Plan(request.Parameters);
        if (!plan.IsValid)
        {
            return new ProfileApplyResponse(request.Profile!, request.DryRun, [], [], null, null, plan.Findings);
        }

        // The templates are made in the order one names another: the extraction and the ontology the compilation names, the
        // compilation each ingestion template names in stages.compile, and the retrieval template the dataset records.
        var used = new List<AppliedTemplate>();
        var references = new Dictionary<TemplateKind, List<string>>();
        async Task<Result<string>> UseAsync(ProfileTemplatePlan template)
        {
            string reference;
            if (!template.NeedsOverride)
            {
                reference = template.Reference;
                used.Add(new AppliedTemplate(template.Kind.ToWire(), reference, false, template.Overrides));
            }
            else
            {
                var name = NameOf(resolved.Value.Name, template);
                if (request.DryRun)
                {
                    reference = name;
                    used.Add(new AppliedTemplate(template.Kind.ToWire(), name, true, template.Overrides));
                }
                else
                {
                    var published = await PublishAsync(name, template, cancellationToken).ConfigureAwait(false);
                    if (published.IsFailure)
                    {
                        return published.Error;
                    }

                    reference = $"{name}@{published.Value.Version}";
                    used.Add(new AppliedTemplate(template.Kind.ToWire(), reference, !published.Value.Unchanged, template.Overrides));
                }
            }

            (references.TryGetValue(template.Kind, out var list) ? list : references[template.Kind] = []).Add(reference);
            return reference;
        }

        foreach (var template in plan.Templates.Where(template => template.Kind is TemplateKind.Ontology or TemplateKind.Extraction))
        {
            if ((await UseAsync(template).ConfigureAwait(false)) is { IsFailure: true } failed)
            {
                return failed.Error;
            }
        }

        string? compilation = null;
        if (plan.Templates.FirstOrDefault(template => template.Kind == TemplateKind.Compilation) is { } compiling)
        {
            var wired = await WiredAsync(compiling, references, cancellationToken).ConfigureAwait(false);
            if (wired.IsFailure)
            {
                return wired.Error;
            }

            var made = await UseAsync(wired.Value).ConfigureAwait(false);
            if (made.IsFailure)
            {
                return made.Error;
            }

            compilation = made.Value;
        }

        foreach (var template in plan.Templates.Where(template => template.Kind == TemplateKind.Retrieval))
        {
            if ((await UseAsync(template).ConfigureAwait(false)) is { IsFailure: true } failed)
            {
                return failed.Error;
            }
        }

        // An ingestion template compiles what it names in stages.compile, so each is made to name the profile's compilation.
        foreach (var template in plan.Ingestion)
        {
            var ingesting = compilation is null ? template : template with { Overrides = new Dictionary<string, JsonNode?>(template.Overrides, StringComparer.Ordinal) { ["/stages/compile"] = compilation } };
            if ((await UseAsync(ingesting).ConfigureAwait(false)) is { IsFailure: true } failed)
            {
                return failed.Error;
            }
        }

        var ingestion = references.GetValueOrDefault(TemplateKind.Ingestion) ?? [];
        var retrieval = references.GetValueOrDefault(TemplateKind.Retrieval)?.FirstOrDefault();
        int? affected = null;
        if (!request.DryRun && ingestion.Count > 0)
        {
            if (datasets.FirstOrDefault() is not { } pins)
            {
                return Error.NotImplemented("dataset.pinning_unavailable", "This host cannot pin a dataset's templates.");
            }

            var pinned = await pins.PinAsync(dataset, ingestion, cancellationToken).ConfigureAwait(false);
            if (pinned.IsFailure)
            {
                return pinned.Error;
            }

            affected = pinned.Value;

            // The dataset keeps the profile and its retrieval template, which retrieval and answers over it then take.
            var recorded = await pins.RecordProfileAsync(dataset, $"{resolved.Value.Name}@{resolved.Value.Version}", retrieval, cancellationToken).ConfigureAwait(false);
            if (recorded.IsFailure)
            {
                return recorded.Error;
            }
        }

        // Ordered as the profile names them: ingestion, ontology, extraction, compilation, retrieval.
        IReadOnlyList<AppliedTemplate> listed = [.. used.OrderBy(template => Order(template.Kind))];
        return new ProfileApplyResponse(resolved.Value.Name, request.DryRun, listed, ingestion, affected, retrieval, []);
    }

    private static int Order(string kind) => kind switch
    {
        "ingestion" => 0,
        "ontology" => 1,
        "extraction" => 2,
        "compilation" => 3,
        _ => 4,
    };

    /// <summary>
    /// The compilation the profile names, with each compiler that takes an extraction or an ontology given the profile's: the
    /// first extraction template the profile names (a tenant one when its parameters made one), and its ontology. A list
    /// replaces its parent's (L04, section 3), so the compilers are written out whole.
    /// </summary>
    private async Task<Result<ProfileTemplatePlan>> WiredAsync(ProfileTemplatePlan compilation, Dictionary<TemplateKind, List<string>> references, CancellationToken cancellationToken)
    {
        var extraction = references.GetValueOrDefault(TemplateKind.Extraction)?.FirstOrDefault();
        var ontology = references.GetValueOrDefault(TemplateKind.Ontology)?.FirstOrDefault();
        if (extraction is null && ontology is null)
        {
            return compilation;
        }

        var resolvedCompilation = await resolver.ResolveAsync(TemplateKind.Compilation, compilation.Reference, forNewPin: true, cancellationToken).ConfigureAwait(false);
        if (resolvedCompilation.IsFailure)
        {
            return resolvedCompilation.Error;
        }

        if (JsonNode.Parse(resolvedCompilation.Value.Document.GetRawText())?["compilers"] is not JsonArray compilers)
        {
            return compilation;
        }

        var changed = false;
        foreach (var compiler in compilers.OfType<JsonObject>())
        {
            changed |= Set(compiler, "extraction", extraction);
            changed |= Set(compiler, "ontology", ontology);
        }

        return changed
            ? compilation with { Overrides = new Dictionary<string, JsonNode?>(compilation.Overrides, StringComparer.Ordinal) { ["/compilers"] = compilers } }
            : compilation;

        // A compiler takes the profile's value where it names one of its own and the profile's differs.
        static bool Set(JsonObject compiler, string member, string? value)
        {
            if (value is null || compiler[member] is not JsonValue current || current.ToString() == value)
            {
                return false;
            }

            compiler[member] = value;
            return true;
        }
    }

    // A built-in profile named without a version, as the catalogue lists it, is its latest version.
    private string Versioned(string reference) =>
        reference.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal) && !reference.Contains('@', StringComparison.Ordinal)
        && cache.BuiltIn.Where(template => template.Kind == TemplateKind.Profile && template.Name == reference).MaxBy(template => template.Version) is { } latest
            ? $"{reference}@{latest.Version}"
            : reference;

    /// <summary>
    /// The tenant template's name: the profile's, the kind, and a hash of the template and its values, so that the same values
    /// give the same name, and so the same template.
    /// </summary>
    internal static string NameOf(string profile, ProfileTemplatePlan template)
    {
        var shortName = profile.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal) ? profile[TemplateReference.BuiltInPrefix.Length..] : profile;
        var overrides = JsonSerializer.Serialize(template.Overrides.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value?.ToJsonString()));
        var hash = ContentHash.OfString($"{template.Reference}\n{overrides}").ToHex()[..10];
        var cleaned = new string([.. shortName.Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-')]).Trim('-');
        return $"{(cleaned.Length == 0 ? "profile" : cleaned[..Math.Min(cleaned.Length, 32)])}-{template.Kind.ToWire()}-{hash}";
    }

    // The tenant template that extends the profile's template with the parameters' values, saved and published.
    private async Task<Result<PublishResponse>> PublishAsync(string name, ProfileTemplatePlan template, CancellationToken cancellationToken)
    {
        var document = ProfileModel.ApplyOverrides(new JsonObject
        {
            ["template"] = TemplateKinds.FormatVersion,
            ["kind"] = template.Kind.ToWire(),
            ["name"] = name,
            ["description"] = $"Made by applying a profile: {template.Reference} with its parameters' values.",
            ["extends"] = template.Reference,
        }, template.Overrides);
        var existing = await templates.GetAsync(template.Kind, name, cancellationToken).ConfigureAwait(false);
        var draft = await templates.SaveDraftAsync(template.Kind, name, new SaveDraftRequest(existing.IsSuccess ? existing.Value.DraftHash : null, JsonSerializer.SerializeToElement(document)), cancellationToken).ConfigureAwait(false);
        if (draft.IsFailure)
        {
            return draft.Error;
        }

        if (draft.Value.Findings.Any(finding => finding.Severity == FindingSeverity.Error))
        {
            return Error.Unprocessable(Invalid, $"The template {name} the profile makes is not valid: {string.Join("; ", draft.Value.Findings.Select(finding => $"{finding.Code} {finding.Message}"))}");
        }

        return await templates.PublishAsync(template.Kind, name, new PublishRequest(draft.Value.DraftHash, "Published by applying a profile."), cancellationToken).ConfigureAwait(false);
    }
}
