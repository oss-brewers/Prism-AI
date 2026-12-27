using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;
using PrismRag.Templates.Engine;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates.Application;

/// <summary>
/// Resolved versions kept in process by their id, without expiry: a version does not change (L04, section 6). Built-in
/// templates are resolved once, from the module's resources.
/// </summary>
internal sealed class ResolvedTemplateCache
{
    private readonly ConcurrentDictionary<Guid, ResolvedTemplate> _versions = new();

    private readonly Lazy<IReadOnlyList<ResolvedTemplate>> _builtIn = new(LoadBuiltIn);

    public IReadOnlyList<ResolvedTemplate> BuiltIn => _builtIn.Value;

    public ResolvedTemplate GetOrAdd(Guid id, Func<ResolvedTemplate> make) => _versions.GetOrAdd(id, _ => make());

    public bool TryGet(Guid id, out ResolvedTemplate template)
    {
        if (_versions.TryGetValue(id, out template!))
        {
            return true;
        }

        template = BuiltIn.FirstOrDefault(builtIn => builtIn.Id.Value == id)!;
        return template is not null;
    }

    /// <summary>The id of a built-in version: made from its identity, so the same in every deployment.</summary>
    public static Guid BuiltInId(string identity) => new(Convert.FromHexString(identity.AsSpan(0, 32)));

    private static List<ResolvedTemplate> LoadBuiltIn() =>
    [
        .. BuiltinTemplates.All.Select(template =>
        {
            var resolved = BuiltinTemplates.Resolve(template);
            var identity = TemplateCanonical.Identity(resolved);
            return new ResolvedTemplate(new TemplateVersionId(BuiltInId(identity)), template.Kind, TemplateReference.BuiltInPrefix + template.Reference.Name, template.Reference.Version ?? 1, identity, JsonSerializer.SerializeToElement(resolved));
        }),
    ];
}

/// <summary>
/// The template store and its life cycle (L04, section 6; work package C4.2): drafts with compare-and-set, publication
/// with resolution and identity, retirement, restoration, the current version, resolution of references and usage.
/// Publication checks form and inheritance here; C4.3's validator adds the other passes.
/// </summary>
internal sealed class TemplateService(TemplatesDbContext context, IKnowledgeContext caller, ResolvedTemplateCache cache, TimeProvider clock) : ITemplateResolver
{
    public const string IdentityPrefix = "sha256:";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static Error NotFound { get; } = Error.NotFound(TemplateErrorCodes.NotFound, "No template of that kind and name, or no such version, that you can read.");

    public static Error RetiredForNewPin { get; } = Error.Conflict(TemplateErrorCodes.Retired, "That version is retired: what already pins it keeps it, but it cannot be pinned anew.");

    private string Subject => caller.Principal?.Subject ?? caller.User?.ToString() ?? "system";

    /// <inheritdoc />
    public async Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken)
    {
        if (!TemplateReference.TryParse(reference, out var parsed))
        {
            return Error.Validation(TemplateErrorCodes.NotFound, $"'{reference}' is not a template reference: name, name@3, name@sha256:<hash> or builtin/name@1.");
        }

        if (parsed.IsBuiltIn)
        {
            var builtIn = cache.BuiltIn.FirstOrDefault(template => template.Kind == kind && template.Name == TemplateReference.BuiltInPrefix + parsed.Name
                && (parsed.Version is { } number ? template.Version == number : template.Identity == parsed.Identity));
            return builtIn is null ? NotFound : builtIn;
        }

        var wire = kind.ToWire();
        var template = await context.Templates.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == wire && row.Name == parsed.Name, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var versions = context.Versions.AsNoTracking().Where(row => row.TemplateId == template.Id);
        var version = parsed.Identity is { } identity
            ? await versions.OrderByDescending(row => row.Number).FirstOrDefaultAsync(row => row.Identity == identity, cancellationToken).ConfigureAwait(false)
            : (parsed.Version ?? template.CurrentVersion) is { } wanted
                ? await versions.SingleOrDefaultAsync(row => row.Number == wanted, cancellationToken).ConfigureAwait(false)
                : null;
        if (version is null)
        {
            return NotFound;
        }

        if (forNewPin && version.IsRetired)
        {
            return RetiredForNewPin;
        }

        return cache.GetOrAdd(version.Id, () => Resolved(kind, template.Name, version));
    }

    /// <inheritdoc />
    public async Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken)
    {
        if (cache.TryGet(id.Value, out var known))
        {
            return known;
        }

        var version = await context.Versions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id.Value, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return NotFound;
        }

        var template = await context.Templates.AsNoTracking().SingleAsync(row => row.Id == version.TemplateId, cancellationToken).ConfigureAwait(false);
        TemplateKinds.TryParse(template.Kind, out var kind);
        return cache.GetOrAdd(version.Id, () => Resolved(kind, template.Name, version));
    }

    public async Task<IReadOnlyList<TemplateSummaryResponse>> ListAsync(TemplateKind? kind, string? search, CancellationToken cancellationToken)
    {
        var rows = context.Templates.AsNoTracking();
        if (kind is { } only)
        {
            var wire = only.ToWire();
            rows = rows.Where(row => row.Kind == wire);
        }

        var own = (await rows.OrderBy(row => row.Kind).ThenBy(row => row.Name).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(row => new TemplateSummaryResponse(row.Id.ToString(), row.Kind, row.Name, row.Description, row.LatestVersion, row.CurrentVersion, row.Draft is not null, row.OwnerSubject, row.UpdatedAt));
        var builtIn = cache.BuiltIn.Where(template => kind is null || template.Kind == kind)
            .GroupBy(template => (template.Kind, template.Name))
            .Select(group =>
            {
                var latest = group.MaxBy(template => template.Version)!;
                var description = latest.Document.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
                return new TemplateSummaryResponse(latest.Id.ToString(), latest.Kind.ToWire(), latest.Name, description, latest.Version, latest.Version, false, "builtin", DateTimeOffset.UnixEpoch);
            });
        var all = builtIn.Concat(own);
        if (!string.IsNullOrWhiteSpace(search))
        {
            all = all.Where(summary => summary.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (summary.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return [.. all];
    }

    public async Task<Result<TemplateResponse>> GetAsync(TemplateKind kind, string name, CancellationToken cancellationToken)
    {
        if (name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal))
        {
            var versions = cache.BuiltIn.Where(template => template.Kind == kind && template.Name == name).OrderByDescending(template => template.Version).ToList();
            if (versions.Count == 0)
            {
                return NotFound;
            }

            var latest = versions[0];
            var description = latest.Document.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            return new TemplateResponse(latest.Id.ToString(), kind.ToWire(), name, description, "builtin", null, null, null, latest.Version, latest.Version,
                [.. versions.Select(version => new TemplateVersionSummary(version.Version, IdentityPrefix + version.Identity, TemplateWire.Published, DateTimeOffset.UnixEpoch))]);
        }

        var template = await FindAsync(kind, name, track: false, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var numbered = await context.Versions.AsNoTracking().Where(row => row.TemplateId == template.Id).OrderByDescending(row => row.Number)
            .Select(row => new { row.Number, row.Identity, row.State, row.PublishedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new TemplateResponse(template.Id.ToString(), template.Kind, template.Name, template.Description, template.OwnerSubject,
            template.Draft is null ? null : JsonSerializer.Deserialize<JsonElement>(template.Draft), template.DraftHash, template.DraftUpdatedAt, template.LatestVersion, template.CurrentVersion,
            [.. numbered.Select(row => new TemplateVersionSummary(row.Number, IdentityPrefix + row.Identity, row.State, row.PublishedAt))]);
    }

    public async Task<Result<TemplateVersionResponse>> GetVersionAsync(TemplateKind kind, string name, int number, bool source, CancellationToken cancellationToken)
    {
        if (name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal))
        {
            var builtIn = cache.BuiltIn.FirstOrDefault(template => template.Kind == kind && template.Name == name && template.Version == number);
            if (builtIn is null)
            {
                return NotFound;
            }

            var document = source
                ? JsonSerializer.SerializeToElement(BuiltinTemplates.All.First(template => template.Kind == kind && TemplateReference.BuiltInPrefix + template.Reference.Name == name && template.Reference.Version == number).Document.Root)
                : builtIn.Document;
            return new TemplateVersionResponse(builtIn.Id.ToString(), kind.ToWire(), name, number, IdentityPrefix + builtIn.Identity, TemplateWire.Published, document, EmptyRefs(), null, "builtin", DateTimeOffset.UnixEpoch, null);
        }

        var template = await FindAsync(kind, name, track: false, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var version = await context.Versions.AsNoTracking().SingleOrDefaultAsync(row => row.TemplateId == template.Id && row.Number == number, cancellationToken).ConfigureAwait(false);
        return version is null ? NotFound : ToResponse(template, version, source);
    }

    /// <summary>Saves a draft (L04, section 6): refused with the current draft when it changed since <c>baseHash</c>.</summary>
    public async Task<Result<DraftResponse>> SaveDraftAsync(TemplateKind kind, string name, SaveDraftRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Document.ValueKind != JsonValueKind.Object || JsonNode.Parse(request.Document.GetRawText()) is not JsonObject document)
        {
            return Invalid([TemplateChecks.Error("TPL-101", string.Empty, "A template is a JSON object.")]);
        }

        var findings = TemplateChecks.Form(kind, name, document);
        if (findings.Any(finding => finding.Code == "TPL-104" && finding.Pointer == "/name" && !Template.IsTenantName(name)))
        {
            // A template the name cannot be stored under is not saved at all.
            return Invalid(findings);
        }

        if (findings.All(finding => finding.Severity != FindingSeverity.Error))
        {
            findings.AddRange((await ResolveDocumentAsync(kind, document, forNewPin: false, cancellationToken).ConfigureAwait(false)).Findings);
        }

        var now = clock.GetUtcNow();
        var template = await FindAsync(kind, name, track: true, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            if (request.BaseHash is not null)
            {
                return DraftChanged(null, null);
            }

            template = Template.Create(Guid.CreateVersion7(), caller.Tenant, kind, name, Subject, now);
            context.Templates.Add(template);
        }

        var draft = document.ToJsonString();
        var hash = TemplateCanonical.Hash(document);
        var head = new TemplateDocument(document);
        if (!template.SaveDraft(request.BaseHash, draft, hash, head.Description, Subject, now))
        {
            return DraftChanged(template.Draft, template.DraftHash);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Another save won the race since this one read the row: the caller starts again from what is stored now.
            context.ChangeTracker.Clear();
            var current = await FindAsync(kind, name, track: false, cancellationToken).ConfigureAwait(false);
            return DraftChanged(current?.Draft, current?.DraftHash);
        }

        return new DraftResponse(name, kind.ToWire(), hash, now, findings);
    }

    /// <summary>Publishes the draft (L04, section 6), or returns the latest version when the draft has its identity.</summary>
    public async Task<Result<PublishResponse>> PublishAsync(TemplateKind kind, string name, PublishRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var template = await FindAsync(kind, name, track: true, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        if (template.Draft is null || !string.Equals(template.DraftHash, request.DraftHash, StringComparison.Ordinal))
        {
            return DraftChanged(template.Draft, template.DraftHash);
        }

        var source = (JsonObject)JsonNode.Parse(template.Draft)!;
        var findings = TemplateChecks.Form(kind, name, source);
        var resolution = findings.Any(finding => finding.Severity == FindingSeverity.Error)
            ? new Resolution(null, [], EmptyRefsNode())
            : await ResolveDocumentAsync(kind, source, forNewPin: true, cancellationToken).ConfigureAwait(false);
        findings.AddRange(resolution.Findings);
        if (findings.Any(finding => finding.Severity == FindingSeverity.Error) || resolution.Resolved is not { } resolved)
        {
            return Invalid(findings);
        }

        resolved["name"] = name;
        var identity = TemplateCanonical.Identity(resolved);
        var latest = template.LatestVersion is { } number
            ? await context.Versions.AsNoTracking().SingleAsync(row => row.TemplateId == template.Id && row.Number == number, cancellationToken).ConfigureAwait(false)
            : null;
        if (latest is not null && latest.Identity == identity)
        {
            return ToPublish(template, latest, unchanged: true, findings);
        }

        var version = template.Publish(Guid.CreateVersion7(), identity, resolved.ToJsonString(), template.Draft, resolution.Refs.ToJsonString(), request.Notes, Subject, clock.GetUtcNow());
        context.Versions.Add(version);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // The template's row changed under this publication (its xmin, or another version took the number): the draft
            // the caller published may no longer be the stored one.
            context.ChangeTracker.Clear();
            var current = await FindAsync(kind, name, track: false, cancellationToken).ConfigureAwait(false);
            return DraftChanged(current?.Draft, current?.DraftHash);
        }

        return ToPublish(template, version, unchanged: false, findings);
    }

    public Task<Result<TemplateResponse>> RetireAsync(TemplateKind kind, string name, int number, CancellationToken cancellationToken) =>
        ChangeVersionAsync(kind, name, number, (_, version) =>
        {
            version.Retire(clock.GetUtcNow());
            return Result.Success();
        }, cancellationToken);

    public Task<Result<TemplateResponse>> RestoreAsync(TemplateKind kind, string name, int number, CancellationToken cancellationToken) =>
        ChangeVersionAsync(kind, name, number, (_, version) =>
        {
            version.Restore();
            return Result.Success();
        }, cancellationToken);

    public Task<Result<TemplateResponse>> SetCurrentAsync(TemplateKind kind, string name, int number, CancellationToken cancellationToken) =>
        ChangeVersionAsync(kind, name, number, (template, version) =>
        {
            if (version.IsRetired)
            {
                return RetiredForNewPin;
            }

            template.SetCurrent(number, clock.GetUtcNow());
            return Result.Success();
        }, cancellationToken);

    /// <summary>
    /// What pins the template's versions. Other templates' references are read from their versions' <c>refs</c>; datasets
    /// and documents pin versions from C4.4, whose pins this answer then lists.
    /// </summary>
    public async Task<Result<TemplateUsageResponse>> UsageAsync(TemplateKind kind, string name, CancellationToken cancellationToken)
    {
        var template = await FindAsync(kind, name, track: false, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var own = await context.Versions.AsNoTracking().Where(row => row.TemplateId == template.Id).Select(row => new { row.Number, row.Identity }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var others = await (from version in context.Versions.AsNoTracking()
                            join owner in context.Templates.AsNoTracking() on version.TemplateId equals owner.Id
                            where version.TemplateId != template.Id
                            select new { owner.Kind, owner.Name, version.Number, version.Refs }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var usage = own.Select(version =>
        {
            var pinned = $"{template.Name}@{IdentityPrefix}{version.Identity}";
            var users = others.Where(other => TemplateRefs(other.Refs).Contains(pinned, StringComparer.Ordinal)).Select(other => $"{other.Kind}/{other.Name}@{other.Number}").ToList();
            return new TemplateVersionUsage(version.Number, users, [], 0);
        }).Where(entry => entry.Templates.Count > 0).ToList();
        return new TemplateUsageResponse(usage);
    }

    /// <summary>
    /// Resolves a document as written (L04, section 3): its parent merged in and the parent's reference pinned. The checks
    /// of pass 2 (<c>TPL-201</c> to <c>TPL-203</c>) are findings; at the draft stage an unresolvable parent is a warning.
    /// </summary>
    internal async Task<Resolution> ResolveDocumentAsync(TemplateKind kind, JsonObject source, bool forNewPin, CancellationToken cancellationToken)
    {
        var refs = EmptyRefsNode();
        var own = (JsonObject)source.DeepClone();
        var head = new TemplateDocument(source);
        if (head.Extends is not { } extends)
        {
            return new Resolution(own, [], refs);
        }

        own.Remove("extends");
        if (!TemplateReference.TryParse(extends, out var parentReference))
        {
            return new Resolution(null, [TemplateChecks.Error("TPL-201", "/extends", $"'{extends}' is not a template reference.", "Write name, name@3, name@sha256:<hash> or builtin/name@1.")], refs);
        }

        if (!parentReference.IsBuiltIn && head.Name is { } self && parentReference.Name == self)
        {
            return new Resolution(null, [TemplateChecks.Error("TPL-203", "/extends", "A template cannot extend itself.")], refs);
        }

        var parent = await ResolveAsync(kind, extends, forNewPin, cancellationToken).ConfigureAwait(false);
        if (parent.IsFailure)
        {
            // TPL-202: a parent of another kind is not found under this kind; say so when it exists under another.
            foreach (var other in TemplateKinds.All.Where(other => other != kind))
            {
                if ((await ResolveAsync(other, extends, forNewPin: false, cancellationToken).ConfigureAwait(false)).IsSuccess)
                {
                    return new Resolution(null, [TemplateChecks.Error("TPL-202", "/extends", $"'{extends}' is a template of the kind '{other.ToWire()}', not '{kind.ToWire()}'.")], refs);
                }
            }

            var message = parent.Error.Code == TemplateErrorCodes.Retired ? $"'{extends}' is retired and cannot be extended anew." : $"'{extends}' names no published template of this kind that you can read.";
            var finding = forNewPin ? TemplateChecks.Error("TPL-201", "/extends", message) : TemplateChecks.Warning("TPL-201", "/extends", message, "Publish the parent first, or name a built-in template.");
            return new Resolution(null, [finding], refs);
        }

        var resolvedParent = (JsonObject)JsonNode.Parse(parent.Value.Document.GetRawText())!;
        var merged = TemplateMerge.Merge(kind, resolvedParent, own);
        var pinned = parentReference.PinnedTo(parent.Value.Identity).ToString();
        ((JsonArray)refs["templates"]!).Add(pinned);
        return new Resolution(merged, [], refs);
    }

    private async Task<Result<TemplateResponse>> ChangeVersionAsync(TemplateKind kind, string name, int number, Func<Template, TemplateVersion, Result> change, CancellationToken cancellationToken)
    {
        var template = await FindAsync(kind, name, track: true, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var version = await context.Versions.SingleOrDefaultAsync(row => row.TemplateId == template.Id && row.Number == number, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return NotFound;
        }

        var changed = change(template, version);
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await GetAsync(kind, name, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Template?> FindAsync(TemplateKind kind, string name, bool track, CancellationToken cancellationToken)
    {
        var wire = kind.ToWire();
        var rows = track ? context.Templates : context.Templates.AsNoTracking();
        return await rows.SingleOrDefaultAsync(row => row.Kind == wire && row.Name == name, cancellationToken).ConfigureAwait(false);
    }

    private static ResolvedTemplate Resolved(TemplateKind kind, string name, TemplateVersion version) =>
        new(new TemplateVersionId(version.Id), kind, name, version.Number, version.Identity, JsonSerializer.Deserialize<JsonElement>(version.Document));

    private static TemplateVersionResponse ToResponse(Template template, TemplateVersion version, bool source) =>
        new(version.Id.ToString(), template.Kind, template.Name, version.Number, IdentityPrefix + version.Identity, version.State,
            JsonSerializer.Deserialize<JsonElement>(source ? version.Source : version.Document), JsonSerializer.Deserialize<JsonElement>(version.Refs),
            version.Notes, version.PublishedBy, version.PublishedAt, version.RetiredAt);

    private static PublishResponse ToPublish(Template template, TemplateVersion version, bool unchanged, IReadOnlyList<TemplateFinding> findings) =>
        new(template.Name, template.Kind, version.Number, IdentityPrefix + version.Identity, unchanged, JsonSerializer.Deserialize<JsonElement>(version.Refs), version.PublishedAt, version.PublishedBy, findings);

    private static Error Invalid(IReadOnlyList<TemplateFinding> findings) =>
        Error.Unprocessable(TemplateErrorCodes.Invalid, findings.FirstOrDefault(finding => finding.Severity == FindingSeverity.Error)?.Message ?? "The template is not valid.")
            .WithMetadata("findings", findings);

    private static Error DraftChanged(string? draft, string? hash) =>
        Error.Conflict(TemplateErrorCodes.DraftChanged, "The draft changed since the version you started from: start again from the current draft.")
            .WithMetadata("draftHash", hash)
            .WithMetadata("draft", draft is null ? null : JsonSerializer.Deserialize<JsonElement>(draft));

    private static JsonObject EmptyRefsNode() => new()
    {
        ["templates"] = new JsonArray(),
        ["skills"] = new JsonArray(),
        ["functions"] = new JsonArray(),
        ["plugins"] = new JsonArray(),
        ["models"] = new JsonArray(),
    };

    private static JsonElement EmptyRefs() => JsonSerializer.SerializeToElement(EmptyRefsNode(), _json);

    private static IEnumerable<string> TemplateRefs(string refs) =>
        JsonNode.Parse(refs) is JsonObject node && node["templates"] is JsonArray templates ? templates.Select(entry => entry?.GetValue<string>() ?? string.Empty) : [];
}

/// <summary>A document resolved for publication: the merged form, the findings of resolution, and what it pinned.</summary>
internal sealed record Resolution(JsonObject? Resolved, IReadOnlyList<TemplateFinding> Findings, JsonObject Refs);
