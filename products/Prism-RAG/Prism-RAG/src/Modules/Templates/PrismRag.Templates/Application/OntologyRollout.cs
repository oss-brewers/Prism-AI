using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates.Application;

/// <summary>
/// Carries a published version of a tenant's ontology forward (design 04, section 11; L04, section 4). References stay
/// pinned: a new version changes nothing until it is rolled out. A roll-out publishes again, round by round, the tenant
/// templates whose latest version pins an older version of the ontology or of a template the roll-out published again
/// (extraction, then compilation, then the ingestion templates that name the compilation), each with those references
/// moved to the new versions and its author's unpublished draft kept; it then pins the datasets that pinned one of those
/// ingestion templates to its new version and, when asked, has them ingest the changed documents again, so the compile
/// backlog recompiles only what rests on the ontology.
/// </summary>
internal sealed class OntologyRollout(TemplatesDbContext context, TemplateService templates, IEnumerable<ITemplateDatasets> datasets)
{
    // A chain longer than this (ontology, extraction, compilation, ingestion and templates extending them) is not followed.
    private const int MaximumRounds = 8;

    private const string IdentityPrefix = "sha256:";

    public async Task<Result<OntologyRolloutResponse>> RollOutAsync(string name, OntologyRolloutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ontologyKind = TemplateKind.Ontology.ToWire();
        var ontology = await context.Templates.AsNoTracking().FirstOrDefaultAsync(template => template.Kind == ontologyKind && template.Name == name, cancellationToken).ConfigureAwait(false);
        if (ontology?.CurrentVersion is not { } current)
        {
            return TemplateService.NotFound;
        }

        var number = request.Version ?? current;
        var versions = await context.Versions.AsNoTracking().Where(version => version.TemplateId == ontology.Id).Select(version => new { version.Number, version.Identity }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (versions.FirstOrDefault(version => version.Number == number) is not { } target)
        {
            return TemplateService.NotFound;
        }

        // The pinned references to replace, by their pinned form, with the reference that replaces them.
        var moved = new Dictionary<string, Moved>(StringComparer.Ordinal);
        foreach (var older in versions.Where(version => version.Identity != target.Identity))
        {
            moved[$"{name}@{IdentityPrefix}{older.Identity}"] = new Moved(ontologyKind, name, $"{name}@{number}");
        }

        var done = new HashSet<Guid> { ontology.Id };
        var rolled = new List<RolledOutTemplate>();
        for (var round = 0; round < MaximumRounds && moved.Count > 0; round++)
        {
            var candidates = await CandidatesAsync(done, moved, cancellationToken).ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                break;
            }

            foreach (var candidate in candidates.OrderBy(candidate => Order(candidate.Kind)).ThenBy(candidate => candidate.Name, StringComparer.Ordinal))
            {
                done.Add(candidate.TemplateId);
                var source = Rewrite(candidate.Kind, candidate.Source, candidate.Document, moved);
                var identities = await context.Versions.AsNoTracking().Where(version => version.TemplateId == candidate.TemplateId).Select(version => version.Identity).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (request.DryRun)
                {
                    rolled.Add(new RolledOutTemplate(candidate.Kind, candidate.Name, candidate.Number, null, null));
                    Move(moved, candidate.Kind, candidate.Name, identities, $"{candidate.Name}@{candidate.Number + 1}");
                    continue;
                }

                var published = await PublishAsync(candidate, source, $"{name}@{number}", cancellationToken).ConfigureAwait(false);
                if (published.IsFailure)
                {
                    rolled.Add(new RolledOutTemplate(candidate.Kind, candidate.Name, candidate.Number, null, published.Error.Message));
                    continue;
                }

                rolled.Add(new RolledOutTemplate(candidate.Kind, candidate.Name, candidate.Number, published.Value.Version, null));
                if (!published.Value.Unchanged)
                {
                    Move(moved, candidate.Kind, candidate.Name, identities.Where(identity => identity != published.Value.Identity.Replace(IdentityPrefix, string.Empty, StringComparison.Ordinal)), $"{candidate.Name}@{published.Value.Version}");
                }
            }
        }

        var pinned = await DatasetsAsync(moved, request, cancellationToken).ConfigureAwait(false);
        return new OntologyRolloutResponse($"{name}@{number}", request.DryRun, rolled, pinned);
    }

    private static void Move(Dictionary<string, Moved> moved, string kind, string name, IEnumerable<string> identities, string written)
    {
        foreach (var identity in identities)
        {
            moved[$"{name}@{IdentityPrefix}{identity}"] = new Moved(kind, name, written);
        }
    }

    // The tenant templates not yet done whose latest version pins one of the references moved.
    private async Task<List<Candidate>> CandidatesAsync(HashSet<Guid> done, Dictionary<string, Moved> moved, CancellationToken cancellationToken)
    {
        var latest = await (from template in context.Templates.AsNoTracking()
                            join version in context.Versions.AsNoTracking() on template.Id equals version.TemplateId
                            where template.LatestVersion == version.Number
                            select new Candidate(template.Id, template.Kind, template.Name, version.Number, version.Source, version.Document, version.Refs))
                           .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. latest.Where(candidate => !done.Contains(candidate.TemplateId) && TemplateRefs(candidate.Refs).Any(moved.ContainsKey))];
    }

    // The candidate's new version: its source as rewritten, published, with the author's unpublished draft put back.
    private async Task<Result<PublishResponse>> PublishAsync(Candidate candidate, JsonObject source, string ontology, CancellationToken cancellationToken)
    {
        if (!TemplateKinds.TryParse(candidate.Kind, out var kind))
        {
            return TemplateService.NotFound;
        }

        var before = await templates.GetAsync(kind, candidate.Name, cancellationToken).ConfigureAwait(false);
        if (before.IsFailure)
        {
            return before.Error;
        }

        var saved = await templates.SaveDraftAsync(kind, candidate.Name, new SaveDraftRequest(before.Value.DraftHash, JsonSerializer.SerializeToElement(source)), cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        var published = await templates.PublishAsync(kind, candidate.Name, new PublishRequest(saved.Value.DraftHash, $"Published by rolling out the ontology {ontology}."), cancellationToken).ConfigureAwait(false);
        var unpublished = before.Value.Draft is { ValueKind: JsonValueKind.Object } draft && !JsonNode.DeepEquals(JsonNode.Parse(draft.GetRawText()), JsonNode.Parse(candidate.Source))
            ? draft
            : (JsonElement?)null;
        if (unpublished is not null || published.IsFailure)
        {
            // The draft the author was writing, or the one that could not be published, is put back as it was.
            var restore = unpublished ?? before.Value.Draft;
            if (restore is { } document)
            {
                await templates.SaveDraftAsync(kind, candidate.Name, new SaveDraftRequest(saved.Value.DraftHash, document), cancellationToken).ConfigureAwait(false);
            }
        }

        return published;
    }

    // The datasets that pin an ingestion template published again, pinned to its new version.
    private async Task<IReadOnlyList<RolledOutDataset>> DatasetsAsync(Dictionary<string, Moved> moved, OntologyRolloutRequest request, CancellationToken cancellationToken)
    {
        var ingestion = TemplateKind.Ingestion.ToWire();
        var replaced = moved.Where(entry => entry.Value.Kind == ingestion).ToDictionary(entry => entry.Key, entry => entry.Value.Written, StringComparer.Ordinal);
        if (replaced.Count == 0 || datasets.FirstOrDefault() is not { } pins)
        {
            return [];
        }

        var found = await pins.PinnedWithAsync(replaced.Keys, cancellationToken).ConfigureAwait(false);
        var results = new List<RolledOutDataset>();
        foreach (var dataset in found)
        {
            IReadOnlyList<string> repinned = [.. dataset.Pins.Select(pin => replaced.GetValueOrDefault(pin, pin))];
            if (request.DryRun)
            {
                results.Add(new RolledOutDataset(dataset.DatasetId, repinned, null, false, null));
                continue;
            }

            var changed = await pins.PinAsync(dataset.DatasetId, repinned, cancellationToken).ConfigureAwait(false);
            if (changed.IsFailure)
            {
                results.Add(new RolledOutDataset(dataset.DatasetId, dataset.Pins, null, false, changed.Error.Message));
                continue;
            }

            var reapplied = request.Reapply && changed.Value > 0 && (await pins.RequestReapplyAsync(dataset.DatasetId, cancellationToken).ConfigureAwait(false)).IsSuccess;
            results.Add(new RolledOutDataset(dataset.DatasetId, repinned, changed.Value, reapplied, null));
        }

        return results;
    }

    /// <summary>
    /// The template's source with every reference the roll-out moved replaced where its resolved document pins it. A value
    /// pinned there that the source only inherits is written into the source, unless it is inherited from a parent the
    /// roll-out publishes again, whose new version <c>extends</c> then names.
    /// </summary>
    internal static JsonObject Rewrite(string kind, string sourceText, string documentText, IReadOnlyDictionary<string, Moved> moved)
    {
        var source = (JsonObject)JsonNode.Parse(sourceText)!;
        var resolved = JsonNode.Parse(documentText)!;
        Moved? parent = null;
        if (source["extends"] is JsonValue extends && TemplateReference.TryParse(extends.ToString(), out var reference))
        {
            parent = moved.Values.FirstOrDefault(entry => entry.Kind == kind && entry.Name == reference.Name);
            if (parent is not null)
            {
                source["extends"] = parent.Written;
            }
        }

        var paths = new List<(List<object> Path, Moved Moved)>();
        Collect(resolved, [], moved, paths);
        foreach (var (path, replacement) in paths)
        {
            if (Ensure(source, resolved, path, copy: parent is null) is { } holder)
            {
                Set(holder, path[^1], replacement.Written);
            }
        }

        return source;
    }

    private static void Collect(JsonNode? node, List<object> path, IReadOnlyDictionary<string, Moved> moved, List<(List<object>, Moved)> found)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var (member, value) in members)
                {
                    Collect(value, [.. path, member], moved, found);
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    Collect(items[i], [.. path, i], moved, found);
                }

                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String && moved.TryGetValue(value.ToString(), out var replacement):
                found.Add((path, replacement));
                break;
        }
    }

    // The node of the source that holds the last segment of the path, copying from the resolved document what the source
    // only inherits when it may; null when the source inherits it from a parent the roll-out moves.
    private static JsonNode? Ensure(JsonObject source, JsonNode resolved, List<object> path, bool copy)
    {
        JsonNode holder = source;
        JsonNode? mirror = resolved;
        for (var i = 0; i < path.Count - 1; i++)
        {
            var next = Child(holder, path[i]);
            mirror = Child(mirror, path[i]);
            if (next is null)
            {
                if (!copy || mirror is null)
                {
                    return null;
                }

                // Inherited: the resolved value is written in whole (a list replaces its parent's), then replaced within.
                Set(holder, path[i], mirror.DeepClone());
                next = Child(holder, path[i])!;
            }

            holder = next;
        }

        return Child(holder, path[^1]) is not null || copy ? holder : null;
    }

    private static JsonNode? Child(JsonNode? node, object segment) => (node, segment) switch
    {
        (JsonObject members, string member) => members[member],
        (JsonArray items, int index) when index < items.Count => items[index],
        _ => null,
    };

    private static void Set(JsonNode holder, object segment, JsonNode? value)
    {
        switch (holder, segment)
        {
            case (JsonObject members, string member):
                members[member] = value;
                break;
            case (JsonArray items, int index) when index < items.Count:
                items[index] = value;
                break;
        }
    }

    private static int Order(string kind) => kind switch
    {
        "ontology" => 0,
        "extraction" => 1,
        "compilation" => 2,
        "retrieval" => 3,
        "ingestion" => 4,
        _ => 5,
    };

    private static IEnumerable<string> TemplateRefs(string refs) =>
        JsonNode.Parse(refs) is JsonObject node && node["templates"] is JsonArray pinned ? pinned.Select(entry => entry?.GetValue<string>() ?? string.Empty) : [];

    /// <summary>A pinned reference the roll-out moved: the kind and name of what it names, and the reference that replaces it.</summary>
    internal sealed record Moved(string Kind, string Name, string Written);

    private sealed record Candidate(Guid TemplateId, string Kind, string Name, int Number, string Source, string Document, string Refs);
}
