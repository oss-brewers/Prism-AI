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
/// dataset's ingestion pins are set to the profile's ingestion templates. The answer names the retrieval template that
/// answers and retrieval then name. A dry run says all this and writes nothing.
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

        var used = new List<AppliedTemplate>();
        foreach (var template in plan.Templates)
        {
            if (!template.NeedsOverride)
            {
                used.Add(new AppliedTemplate(template.Kind.ToWire(), template.Reference, false, template.Overrides));
                continue;
            }

            var name = NameOf(resolved.Value.Name, template);
            if (request.DryRun)
            {
                used.Add(new AppliedTemplate(template.Kind.ToWire(), name, true, template.Overrides));
                continue;
            }

            var published = await PublishAsync(name, template, cancellationToken).ConfigureAwait(false);
            if (published.IsFailure)
            {
                return published.Error;
            }

            used.Add(new AppliedTemplate(template.Kind.ToWire(), $"{name}@{published.Value.Version}", !published.Value.Unchanged, template.Overrides));
        }

        var ingestion = used.Where(template => template.Kind == TemplateKind.Ingestion.ToWire()).Select(template => template.Reference).ToList();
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
        }

        var retrieval = used.FirstOrDefault(template => template.Kind == TemplateKind.Retrieval.ToWire())?.Reference;
        return new ProfileApplyResponse(resolved.Value.Name, request.DryRun, used, ingestion, affected, retrieval, []);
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
