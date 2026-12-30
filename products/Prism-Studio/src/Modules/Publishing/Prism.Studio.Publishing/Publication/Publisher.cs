using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Design;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Publishing.Resolution;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Publication;

/// <summary>A request to publish a design's draft (L09, section 2.3).</summary>
public sealed record PublishBody
{
    /// <summary>The hash of the draft the builder looked at.</summary>
    public string? DraftHash { get; init; }

    /// <summary>What the version brings, for the version panel.</summary>
    public string? Notes { get; init; }

    /// <summary>The apps of the design to set live on the version, by identifier or slug: the version and every app's switch are committed in one
    /// transaction, or nothing is. Absent or empty, no app's live version changes.</summary>
    public IReadOnlyList<string>? SetLive { get; init; }
}

/// <summary>An app whose live version a publication set (<c>setLive</c>).</summary>
public sealed record PublicationLiveView
{
    /// <summary>The app.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its slug.</summary>
    public required string App { get; init; }

    /// <summary>The version that is live now: the publication's.</summary>
    public required int Version { get; init; }

    /// <summary>The version that was live before; absent when the app was not live.</summary>
    public int? From { get; init; }
}

/// <summary>A person, by id and name.</summary>
/// <param name="Id">The person.</param>
/// <param name="Name">Their name.</param>
public sealed record PublisherView(string Id, string Name);

/// <summary>A version of a design.</summary>
/// <param name="Id">The version.</param>
/// <param name="Number">Its number.</param>
/// <param name="DocumentHash">The hash of the document it was built from.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="PublishedBy">By whom.</param>
public sealed record VersionView(Guid Id, int Number, string DocumentHash, DateTimeOffset PublishedAt, PublisherView PublishedBy)
{
    /// <summary>What it brings.</summary>
    public string? Notes { get; init; }
}

/// <summary>What a version runs: an artefact by kind, name and version; for a context layer, the layer by its slug and number.</summary>
/// <param name="Kind"><c>agent</c>, <c>workflow</c> or <c>context</c>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">Its version.</param>
public sealed record EntryView(string Kind, string Name, string Version);

/// <summary>An artefact of a version, with its content's hash; for a context layer, a template Prism-RAG stored, with its identity as version and hash.</summary>
/// <param name="Kind"><c>agent</c> or <c>workflow</c>; for a context layer, <c>ingestion-template</c>, <c>extraction-template</c>, <c>compilation-template</c> or
/// <c>retrieval-template</c>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">Its version.</param>
/// <param name="Hash">Its content's hash.</param>
public sealed record ArtefactView(string Kind, string Name, string Version, string Hash);

/// <summary>A warning of the validator at the publish stage.</summary>
/// <param name="Code">The rule.</param>
/// <param name="Severity"><c>warning</c> or <c>info</c>.</param>
/// <param name="Message">Its message.</param>
public sealed record WarningView(string Code, string Severity, string Message)
{
    /// <summary>The node it concerns.</summary>
    public string? NodeId { get; init; }

    /// <summary>Where in the document.</summary>
    public string? Pointer { get; init; }
}

/// <summary>A publication's answer (L09, section 2.3).</summary>
/// <param name="Version">The version: the new one, or the latest when the draft equals it.</param>
/// <param name="Unchanged">True when the draft and its pins equal the latest version's.</param>
/// <param name="Entry">What to run.</param>
/// <param name="Artefacts">Every artefact of the version, the entry first.</param>
/// <param name="Pins">What the version was built from.</param>
/// <param name="Warnings">The validator's warnings.</param>
/// <param name="LiveIn">The apps of this design, which the client offers to make live.</param>
public sealed record PublicationView(VersionView Version, bool Unchanged, EntryView Entry, IReadOnlyList<ArtefactView> Artefacts, JsonElement Pins,
    IReadOnlyList<WarningView> Warnings, IReadOnlyList<string> LiveIn)
{
    /// <summary>The apps the publication set live on the version, when the request named any (<c>setLive</c>): every one of them, since the
    /// version and the switches are committed together. Absent when the request named none.</summary>
    public IReadOnlyList<PublicationLiveView>? Live { get; init; }
}

/// <summary>A design of a release: the design and the hash of its draft the builder looked at.</summary>
public sealed record ReleaseItem
{
    /// <summary>The design's slug.</summary>
    public string? Design { get; init; }

    /// <summary>The hash of its draft.</summary>
    public string? DraftHash { get; init; }
}

/// <summary>A request to publish several designs of a solution together (L04, section 7.1).</summary>
public sealed record ReleaseBody
{
    /// <summary>The designs.</summary>
    public IReadOnlyList<ReleaseItem>? Designs { get; init; }

    /// <summary>What the release brings.</summary>
    public string? Notes { get; init; }
}

/// <summary>A release's answer: each design's publication, in the order they were published, and the designs that changed and were not listed,
/// which the listed ones were published against at their latest version.</summary>
/// <param name="Release">The release; null when every design was unchanged.</param>
/// <param name="Number">Its number in the solution.</param>
/// <param name="Publications">Each listed design's publication.</param>
/// <param name="Unlisted">The designs the listed ones name whose drafts differ from their latest version.</param>
public sealed record ReleaseView(Guid? Release, int? Number, IReadOnlyList<PublicationView> Publications, IReadOnlyList<string> Unlisted);

/// <summary>A test publication of a draft (L04, section 9): what to run, and the design it is of.</summary>
/// <param name="Design">The design.</param>
/// <param name="Entry">The entry artefact.</param>
/// <param name="Artefacts">Every artefact, the entry first.</param>
public sealed record TestPublication(DesignHandle Design, ArtefactRef Entry, IReadOnlyList<ArtefactRef> Artefacts);

/// <summary>A test publication of one node of a flow's draft, cut out to run alone (L09, section 3.11): what to run, the design it is of, and the
/// run's message.</summary>
/// <param name="Design">The design.</param>
/// <param name="Entry">The entry artefact: the one-node flow.</param>
/// <param name="Artefacts">Every artefact, the entry first.</param>
/// <param name="Query">The run's message.</param>
public sealed record NodeTestPublication(DesignHandle Design, ArtefactRef Entry, IReadOnlyList<ArtefactRef> Artefacts, string Query);

/// <summary>Publishes designs' drafts (T6.5, T6.6; L04, sections 7, 7.1 and 9). Steps 2 to 6 prepare a publication: read the draft and compare its
/// hash; validate passes 1 to 6 at the stage of the mode against the policy in force; resolve; compile. Step 8 commits one or several in one
/// transaction that locks the designs in identifier order, checks each draft again, writes the versions and every artefact, moves
/// <c>latest_version</c>, and writes the outbox events and the audit records. Nothing is written unless all of it is. A draft whose hash and pins
/// equal the latest version's is answered with that version, unchanged; a request repeated under its key is answered as it was. A test publication
/// writes only artefacts, which expire in an hour. A publication that names apps to set live (<c>setLive</c>) moves each app's live version in that
/// same transaction, through the Apps module (<see cref="IPublicationLive"/>): the version and every switch, or nothing.</summary>
public sealed class Publisher(IDesignDrafts drafts, ReferenceResolver resolver, INodeCatalogueProvider nodes, StudioDataSource source, IWorkspaceContext context,
    OutboxWriter outbox, IUserDirectory directory, TimeProvider time, ContextPassSeven passSeven, IPublicationLive? liveApps = null)
{
    /// <summary>The most apps one publication sets live.</summary>
    public const int MaxLiveApps = 50;

    /// <summary>The integration event a publication announces.</summary>
    public const string PublishedEvent = "studio.design.published";

    /// <summary>How long a test publication's artefacts live.</summary>
    public static readonly TimeSpan TestLifetime = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly string StudioVersion = typeof(Publisher).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>Hooks a test uses to fail a publication at a step: before the transaction, inside it, and after it commits.</summary>
    internal Func<string, ValueTask>? Fault { get; set; }

    /// <summary>Publishes. A refusal carries its code: draft changed, invalid, unresolved, conflict, or the artefact collision of a defect; and
    /// for the apps to set live, the refusals of a change of a live version. <paramref name="requester"/> names who asked, when the caller applies
    /// a publication that waited for a second person.</summary>
    public Task<Result<PublicationView>> PublishAsync(string solution, string design, PublishBody? body, string? idempotencyKey, CancellationToken ct,
        PublicationLiveRequester? requester = null) =>
        MeasuredAsync("publish", design, () => PublishStepsAsync(solution, design, body, idempotencyKey, requester, ct), view => [view]);

    // studio.publish (L11, section 5) and prism.studio.publications and publication.duration (design 09, section 4): the design, the mode, the
    // artefacts written and the outcome, a refusal by its code.
    private async Task<Result<T>> MeasuredAsync<T>(string mode, string? design, Func<Task<Result<T>>> work, Func<T, IReadOnlyList<PublicationView>> views)
    {
        using var span = StudioTelemetry.Start(StudioTelemetry.Publishing, "studio.publish");
        span?.SetTag(StudioTelemetry.DesignAttribute, design).SetTag("prism.studio.mode", mode);
        var began = time.GetTimestamp();
        var result = await work();
        var published = result.IsSuccess ? views(result.Value!) : [];
        var outcome = result.IsSuccess ? StudioInstruments.Ok : result.Error!.Code;
        var kind = published.Count == 0 ? "none" : string.Join(",", published.Select(v => v.Entry.Kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        span?.SetTag(StudioInstruments.KindAttribute, kind).SetTag("prism.studio.artefacts", published.Sum(v => v.Artefacts.Count)).SetTag(StudioInstruments.OutcomeAttribute, outcome);
        StudioInstruments.Publications.Add(Math.Max(1, published.Count), new KeyValuePair<string, object?>(StudioInstruments.KindAttribute, kind),
            new KeyValuePair<string, object?>(StudioInstruments.OutcomeAttribute, outcome));
        StudioInstruments.PublicationDuration.Record(time.GetElapsedTime(began).TotalSeconds, new KeyValuePair<string, object?>(StudioInstruments.OutcomeAttribute, outcome));
        return result;
    }

    private async Task<Result<PublicationView>> PublishStepsAsync(string solution, string design, PublishBody? body, string? idempotencyKey, PublicationLiveRequester? requester,
        CancellationToken ct)
    {
        if (body?.DraftHash is not { Length: > 0 } draftHash)
        {
            return Field("draftHash", "A publication names the hash of the draft it publishes.");
        }

        if (body.Notes is { Length: > 4000 })
        {
            return Field("notes", "Notes have at most 4,000 characters.");
        }

        if (LiveNames(body) is not { } named)
        {
            return SetLiveField();
        }

        // Step 1: the caller may publish this design.
        var found = await drafts.FindAsync(solution, design, Permission.Publish, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        var request = RequestHash(found.Value.Id, body);
        if (idempotencyKey is { } key && await StoredAsync(principal.Workspace, found.Value.Id, key, request, ct) is { } stored)
        {
            return stored;
        }

        // The apps to set live, before anything is prepared: each one of this design's that the caller may set the live version of.
        var apps = await LiveAppsAsync(found.Value.Id, named, requester, ct);
        if (!apps.IsSuccess)
        {
            return apps.Error!;
        }

        var prepared = await PrepareAsync(found.Value, solution, design, draftHash, PublicationMode.Publish, new ResolutionScope(ResolutionMode.Publish, solution), ct);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var reason = LiveReason(body.Notes);
        if (prepared.Value!.Unchanged is { } same)
        {
            var unchanged = await ViewAsync(same, unchanged: true, prepared.Value.Validation.Findings, principal.Workspace, found.Value.Id, ct);
            return apps.Value!.Count == 0 ? unchanged : await SetLiveAsync(unchanged, found.Value.Id, apps.Value, same.Number, reason, requester, ct);
        }

        // An app whose live version evaluation sets gate takes no version that no run of its sets has passed, and this one is made only now.
        if (apps.Value!.Count > 0 && await liveApps!.GatesAsync(apps.Value, prepared.Value.Number!.Value, ct) is { } gate)
        {
            return gate;
        }

        await FaultAsync("before");
        var committed = await CommitAsync([prepared.Value], release: false, body.Notes, idempotencyKey is { } remember ? (remember, request) : null, ct,
            apps.Value.Count == 0 ? null : new LiveSwitch(apps.Value, reason, requester));
        if (!committed.IsSuccess)
        {
            return committed.Error!;
        }

        await FaultAsync("after");
        return committed.Value!.Views[0];
    }

    // The apps a publication names to set live: at most fifty, each named by an identifier or a slug; null when the list is not that.
    private static List<string>? LiveNames(PublishBody body)
    {
        if (body.SetLive is not { Count: > 0 } named)
        {
            return [];
        }

        var names = named.Select(n => n?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        return names.Count > MaxLiveApps || names.Any(n => n.Length is 0 or > 100) ? null : names;
    }

    private static Error SetLiveField() => Field("setLive", $"setLive names at most {MaxLiveApps} apps of the design, each by its identifier or slug.");

    // The reason of a live version a publication set: what the version brings, as its notes say, within the length a reason has.
    private static string? LiveReason(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes.Trim() is { Length: > 2000 } cut ? cut[..2000] : notes.Trim();

    private async Task<Result<IReadOnlyList<PublicationLiveApp>>> LiveAppsAsync(Guid design, List<string> named, PublicationLiveRequester? requester, CancellationToken ct)
    {
        if (named.Count == 0)
        {
            return Result.Success<IReadOnlyList<PublicationLiveApp>>([]);
        }

        if (liveApps is null)
        {
            return Field("setLive", "This host does not serve apps: publish, then set the version live where the apps are served.");
        }

        return await liveApps.FindAsync(design, named, requester, ct);
    }

    // The draft equals the latest version: nothing is published, and the apps named are set live on that version, all in one transaction or none.
    // The version exists, so each app's evaluation gates are asked about it as PUT …/apps/{app}/live asks.
    private async Task<Result<PublicationView>> SetLiveAsync(PublicationView view, Guid design, IReadOnlyList<PublicationLiveApp> apps, int version, string? reason,
        PublicationLiveRequester? requester, CancellationToken ct)
    {
        if (await liveApps!.GatesAsync(apps, version, ct) is { } gate)
        {
            return gate;
        }

        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        var changed = await liveApps.ApplyAsync(tx.Transaction, design, apps, version, reason, requester, ct);
        if (!changed.IsSuccess)
        {
            return changed.Error!;
        }

        await FaultAsync("live");
        await tx.CommitAsync(ct);
        return view with { Live = LiveViews(changed.Value!) };
    }

    private static List<PublicationLiveView> LiveViews(IReadOnlyList<PublicationLiveChange> changes) =>
        [.. changes.OrderBy(c => c.Slug, StringComparer.Ordinal).Select(c => new PublicationLiveView { Id = c.Id, App = c.Slug, Version = c.Version, From = c.From })];

    /// <summary>Steps 1 to 6 without the transaction, for a publication that waits for a second person: refused as the publication would be, the
    /// apps it names to set live included. The answer is the apps, by slug, which the pending change records.</summary>
    public async Task<Result<IReadOnlyList<string>>> CheckAsync(string solution, string design, PublishBody? body, CancellationToken ct)
    {
        if (body?.DraftHash is not { Length: > 0 } draftHash)
        {
            return Field("draftHash", "A publication names the hash of the draft it publishes.");
        }

        if (body.Notes is { Length: > 4000 })
        {
            return Field("notes", "Notes have at most 4,000 characters.");
        }

        if (LiveNames(body) is not { } named)
        {
            return SetLiveField();
        }

        var found = await drafts.FindAsync(solution, design, Permission.Publish, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var apps = await LiveAppsAsync(found.Value.Id, named, null, ct);
        if (!apps.IsSuccess)
        {
            return apps.Error!;
        }

        var prepared = await PrepareAsync(found.Value!, solution, design, draftHash, PublicationMode.Publish, new ResolutionScope(ResolutionMode.Publish, solution), ct,
            publishContext: false);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        // The version the apps would take: the latest when the draft equals it, or the next, which no evaluation has run against.
        if (apps.Value!.Count > 0 && await liveApps!.GatesAsync(apps.Value, prepared.Value!.Unchanged?.Number ?? prepared.Value.Number!.Value, ct) is { } gate)
        {
            return gate;
        }

        return Result.Success<IReadOnlyList<string>>([.. apps.Value.Select(a => a.Slug)]);
    }

    /// <summary>Publishes several designs of a solution together (L04, section 7.1): ordered so that a design comes after those it names, each
    /// resolving an earlier one to the version this release is about to give it, then one transaction for all. If any fails, nothing is written.</summary>
    public Task<Result<ReleaseView>> ReleaseAsync(string solution, ReleaseBody? body, CancellationToken ct) =>
        MeasuredAsync("release", null, () => ReleaseStepsAsync(solution, body, ct), release => release.Publications);

    private async Task<Result<ReleaseView>> ReleaseStepsAsync(string solution, ReleaseBody? body, CancellationToken ct)
    {
        if (body?.Designs is not { Count: > 0 } items || items.Any(i => i.Design is not { Length: > 0 } || i.DraftHash is not { Length: > 0 }))
        {
            return Field("designs", "A release lists its designs, each with the hash of the draft it publishes.");
        }

        if (items.Select(i => i.Design).Distinct(StringComparer.Ordinal).Count() != items.Count)
        {
            return Field("designs", "A release lists a design once.");
        }

        if (body.Notes is { Length: > 4000 })
        {
            return Field("notes", "Notes have at most 4,000 characters.");
        }

        var handles = new Dictionary<string, DesignHandle>(StringComparer.Ordinal);
        var named = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var found = await drafts.FindAsync(solution, item.Design!, Permission.Publish, ct);
            if (!found.IsSuccess)
            {
                return found.Error!;
            }

            handles[item.Design!] = found.Value!;
            var draft = await drafts.ReadDraftAsync(found.Value!, ct);
            named[item.Design!] = draft is null || CanvasReader.Read(draft.Document) is not { IsReadable: true } reading ? []
                : [.. AcceptedValues.Of(reading.Document, nodes.Catalogue).Where(v => v.Accepts.Kind == "design").Select(v => v.Value)
                    .Where(v => v != item.Design && items.Any(i => i.Design == v)).Distinct(StringComparer.Ordinal)];
        }

        if (Order(items.Select(i => i.Design!).ToList(), named) is not { } order)
        {
            return StudioErrors.Create(StudioErrors.DesignInvalid, "The designs of the release name each other in a cycle (CNV-502).");
        }

        var principal = context.RequirePrincipal();
        var listedSet = items.Select(i => i.Design!).ToHashSet(StringComparer.Ordinal);
        var releasing = new Dictionary<string, ResolvedDesign>(StringComparer.Ordinal);
        var prepared = new List<Prepared>();
        var unchanged = new List<PublicationView>();
        foreach (var slug in order)
        {
            var item = items.Single(i => i.Design == slug);
            var scope = new ResolutionScope(ResolutionMode.Release, solution) { Release = new Dictionary<string, ResolvedDesign>(releasing, StringComparer.Ordinal) };
            var one = await PrepareAsync(handles[slug], solution, slug, item.DraftHash!, PublicationMode.Publish, scope, ct, listedSet);
            if (!one.IsSuccess)
            {
                return one.Error!;
            }

            if (one.Value!.Unchanged is { } same)
            {
                unchanged.Add(await ViewAsync(same, unchanged: true, one.Value.Validation.Findings, principal.Workspace, handles[slug].Id, ct));
                continue;
            }

            prepared.Add(one.Value);

            // A context layer is named by its live version, which a release does not move: it is activated in a second step (L04, section 10).
            if (one.Value.Compiled.Entry is { } entry)
            {
                releasing[slug] = new ResolvedDesign(slug, one.Value.Document.Kind, one.Value.Number!.Value)
                {
                    Artefacts = [.. one.Value.Compiled.Artefacts.Select(a => a.Ref)],
                    AgentPlan = entry.AgentPlan,
                };
            }
        }

        Guid? release = null;
        int? number = null;
        var views = new List<PublicationView>();
        if (prepared.Count > 0)
        {
            var committed = await CommitAsync(prepared, release: true, body.Notes, null, ct);
            if (!committed.IsSuccess)
            {
                return committed.Error!;
            }

            (release, number) = (committed.Value!.Release, committed.Value.ReleaseNumber);
            views.AddRange(committed.Value.Views);
        }

        // A design the listed ones name that changed and was not listed: they were published against its latest version.
        var listed = items.Select(i => i.Design!).ToHashSet(StringComparer.Ordinal);
        var unlisted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var slug in prepared.SelectMany(p => p.Pins.Designs.Keys).Where(s => !listed.Contains(s)).Distinct(StringComparer.Ordinal))
        {
            var other = await drafts.FindAsync(solution, slug, Permission.Read, ct);
            if (other.IsSuccess && await drafts.ReadDraftAsync(other.Value!, ct) is { } draft
                && (await LatestAsync(principal.Workspace, other.Value!.Id, ct))?.DocumentHash != draft.Hash)
            {
                unlisted.Add(slug);
            }
        }

        return new ReleaseView(release, number, [.. views, .. unchanged], [.. unlisted]);
    }

    /// <summary>A test publication of a draft (L04, section 9): no comparison with the latest version, the test stage, no version row, and artefacts
    /// that expire in an hour; an unchanged agent's artefact is the published one, which keeps no expiry.</summary>
    public async Task<Result<TestPublication>> TestAsync(string solution, string design, string? draftHash, CancellationToken ct)
    {
        if (draftHash is not { Length: > 0 })
        {
            return Field("draftHash", "A test names the hash of the draft it runs.");
        }

        var found = await drafts.FindAsync(solution, design, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var prepared = await PrepareAsync(found.Value!, solution, design, draftHash, PublicationMode.Test, new ResolutionScope(ResolutionMode.Test, solution), ct);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var refs = await WriteTestAsync(prepared.Value!.Compiled, ct);
        return new TestPublication(found.Value!, refs[0], refs);
    }

    /// <summary>A test publication of one node of a flow's draft, cut out to run alone (L09, section 3.11; <see cref="NodeHarness"/>): the draft, read
    /// as the builder saw it, gives a flow of its begin and the node with the input given; that flow is validated at the test stage, resolved and
    /// compiled, and its artefacts written to expire in an hour, as a draft's test publication's are.</summary>
    /// <param name="solution">The solution.</param>
    /// <param name="design">The design.</param>
    /// <param name="draftHash">The hash of the draft the builder looked at.</param>
    /// <param name="node">The node.</param>
    /// <param name="input">The values of what the node refers to, by reference root.</param>
    /// <param name="fromDesign">The design of the earlier run the input was taken from, which must be this one; null for an input by hand.</param>
    /// <param name="ct">Cancels the publication.</param>
    public async Task<Result<NodeTestPublication>> TestNodeAsync(string solution, string design, string? draftHash, string node, JsonElement input, Guid? fromDesign,
        CancellationToken ct)
    {
        if (draftHash is not { Length: > 0 })
        {
            return Field("draftHash", "A test names the hash of the draft it runs.");
        }

        var found = await drafts.FindAsync(solution, design, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var handle = found.Value!;
        if (fromDesign is { } other && other != handle.Id)
        {
            return Field("fromRun", "The run is of another design than this one.");
        }

        if (await drafts.ReadDraftAsync(handle, ct) is not { } draft)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The design has no draft.");
        }

        if (draft.Hash != draftHash)
        {
            return DraftChanged(draft.Hash);
        }

        var reading = CanvasReader.Read(draft.Document);
        if (!reading.IsReadable)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, reading.Problem.Message);
        }

        var harness = NodeHarness.Build(reading.Document, node, input, nodes.Catalogue);
        if (!harness.IsSuccess)
        {
            return harness.Error!;
        }

        var document = harness.Value!.Document;
        var validation = await drafts.ValidateAsync(handle, CanvasWriter.Text(document), forTest: true, ct);
        if (validation.Findings.Any(f => f.Severity == FindingSeverity.Error))
        {
            return Invalid(validation.Findings);
        }

        var resolved = await resolver.ResolveAsync(document, nodes.Catalogue, new ResolutionScope(ResolutionMode.Test, solution), ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error!;
        }

        var compiled = new FlowCompiler().Compile(new CompilationInput
        {
            Workspace = context.RequirePrincipal().Workspace,
            SolutionSlug = solution,
            DesignSlug = design,
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = resolved.Value!.References,
            Nodes = nodes.Catalogue,
            Mode = PublicationMode.Test,
        });
        if (compiled.HasErrors)
        {
            return Invalid(compiled.Findings);
        }

        var refs = await WriteTestAsync(compiled, ct);
        return new NodeTestPublication(handle, refs[0], refs, harness.Value.Query);
    }

    // A test publication's artefacts, which expire in an hour.
    private async Task<List<ArtefactRef>> WriteTestAsync(CompilationResult compiled, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var expires = time.GetUtcNow() + TestLifetime;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            var writer = new PostgreSqlArtifactWriter(source, time);
            foreach (var artefact in compiled.Artefacts)
            {
                await writer.AddAsync(tx, new PublishedArtefact(principal.Workspace, artefact.Ref)
                {
                    Schema = artefact.Schema,
                    Content = artefact.Content.ToArray(),
                    ContentHash = Canonical.Hash(JsonNode.Parse(artefact.Content.Span)),
                    ExpiresAt = expires,
                }, ct);
            }

            await tx.CommitAsync(ct);
        }

        return [.. compiled.Artefacts.Select(a => a.Ref)];
    }

    /// <summary>Kahn's order: a design after those it names among the listed; null for a cycle.</summary>
    internal static List<string>? Order(IReadOnlyList<string> designs, IReadOnlyDictionary<string, IReadOnlyList<string>> named)
    {
        var waiting = designs.ToDictionary(d => d, d => named.TryGetValue(d, out var n) ? n.Count(designs.Contains) : 0, StringComparer.Ordinal);
        var ready = new SortedSet<string>(waiting.Where(w => w.Value == 0).Select(w => w.Key), StringComparer.Ordinal);
        var order = new List<string>();
        while (ready.Count > 0)
        {
            var next = ready.Min!;
            ready.Remove(next);
            order.Add(next);
            foreach (var other in designs.Where(d => named.TryGetValue(d, out var n) && n.Contains(next)))
            {
                if (--waiting[other] == 0)
                {
                    ready.Add(other);
                }
            }
        }

        return order.Count == designs.Count ? order : null;
    }

    // A context layer (T10.4; L04, section 7): passes 1 to 6, then pass 7 through its binding's Prism-RAG, so that what Prism-RAG would refuse is shown
    // on the node that caused it; resolution; compilation to a plan; then step 7, the plan stored in Prism-RAG, which answers the identities the
    // version records. Step 7 is outside the transaction: what it stores is content-addressed, so that a publication that fails after it leaves
    // templates nothing pins, and its repeat stores nothing twice and adopts them. A context layer is never test-published.
    private async Task<Result<Prepared>> ContextLayerAsync(DesignHandle handle, string solution, DraftSnapshot draft, CanvasDocument document, Principal principal,
        PublicationMode mode, ResolutionScope scope, IReadOnlySet<string>? release, bool publishContext, CancellationToken ct)
    {
        if (!passSeven.Installed)
        {
            return StudioErrors.Create(StudioErrors.ContextNotInstalled, "A context layer is published to Prism-RAG, which this deployment does not have.");
        }

        if (mode == PublicationMode.Test)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "A context layer is tried on a sample, not test-published.");
        }

        var validation = await drafts.ValidateAsync(handle, draft.Document, forTest: false, ct, release);
        IReadOnlyList<Finding> context;
        try
        {
            context = await passSeven.ValidateAsync(principal, document, nodes.Catalogue, PublicationStage.Publish, ct, handle.Slug);
        }
        catch (PlaneException exception)
        {
            return exception.Error;
        }

        if (validation.Findings.Any(f => f.Severity == FindingSeverity.Error))
        {
            return Invalid([.. validation.Findings, .. context]);
        }

        if (context.Any(f => f.Severity == FindingSeverity.Error))
        {
            return Rejected(context);
        }

        validation = validation with { Findings = [.. validation.Findings, .. context] };
        var resolved = await resolver.ResolveAsync(document, nodes.Catalogue, scope, ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error!;
        }

        var (references, pins) = resolved.Value!;
        var latest = await LatestAsync(principal.Workspace, handle.Id, ct);
        if (latest is { } same && same.DocumentHash == draft.Hash && same.PinsHash == pins.Hash())
        {
            return new Prepared(handle, solution, handle.Slug, draft, document, validation, pins, new CompilationResult([], []), null) { Unchanged = same };
        }

        var number = (latest?.Number ?? 0) + 1;
        var compiled = ContextCompiler.Plan(new CompilationInput
        {
            Workspace = principal.Workspace,
            SolutionSlug = solution,
            DesignSlug = handle.Slug,
            Document = document,
            DocumentHash = draft.Hash,
            References = references,
            Nodes = nodes.Catalogue,
            Mode = mode,
            VersionNumber = number,
        });
        var prepared = new Prepared(handle, solution, handle.Slug, draft, document, validation, pins, new CompilationResult([], []) { Context = compiled }, number);
        if (!publishContext)
        {
            return prepared;
        }

        // Step 7.
        var plan = await WithSkillFilesAsync(compiled.Plan, principal.Workspace, ct);
        ContextPublication published;
        try
        {
            published = await passSeven.Plane.PublishAsync(principal, plan.Binding, plan, ct);
        }
        catch (PlaneException exception) when (exception.Error.Code == StudioErrors.ContextRejected)
        {
            return Rejected(ContextPassSeven.Land(document, nodes.Catalogue, exception.Error, compiled.Origins), exception.Error);
        }
        catch (PlaneException exception)
        {
            return exception.Error;
        }

        await FaultAsync("context");
        return prepared with { Context = ContextArtefacts.Of(plan.Binding, published) };
    }

    // The bytes of each skill's files, from Studio's blobs, which the plan names by hash: Prism-RAG is sent the files themselves.
    private async Task<ContextPlan> WithSkillFilesAsync(ContextPlan plan, WorkspaceId workspace, CancellationToken ct)
    {
        if (plan.Skills.Count == 0)
        {
            return plan;
        }

        var hashes = plan.Skills.SelectMany(s => s.Files).Select(f => f.Hash).Distinct(StringComparer.Ordinal).ToArray();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var read = tx.Command("SELECT hash, content FROM prism_studio.blobs WHERE workspace_id = prism_studio.current_workspace() AND hash = ANY(@hashes)");
            read.Parameters.AddWithValue("hashes", hashes);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                contents[reader.GetString(0)] = (byte[])reader.GetValue(1);
            }
        }

        return plan with
        {
            Skills = [.. plan.Skills.Select(s => s with { Files = [.. s.Files.Select(f => contents.TryGetValue(f.Hash, out var bytes) ? f with { Content = bytes } : f)] })],
        };
    }

    private async Task<Result<Prepared>> PrepareAsync(DesignHandle handle, string solution, string design, string draftHash, PublicationMode mode, ResolutionScope scope,
        CancellationToken ct, IReadOnlySet<string>? release = null, bool publishContext = true)
    {
        var principal = context.RequirePrincipal();

        // Step 2: the draft, as the builder saw it.
        if (await drafts.ReadDraftAsync(handle, ct) is not { } draft)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The design has no draft.");
        }

        if (draft.Hash != draftHash)
        {
            return DraftChanged(draft.Hash);
        }

        var reading = CanvasReader.Read(draft.Document);
        if (!reading.IsReadable)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, reading.Problem.Message);
        }

        if (reading.Document.Kind == CanvasKind.Context)
        {
            return await ContextLayerAsync(handle, solution, draft, reading.Document, principal, mode, scope, release, publishContext, ct);
        }

        // Steps 3 and 4: validation at the stage of the mode, against the policy in force.
        var validation = await drafts.ValidateAsync(handle, draft.Document, forTest: mode == PublicationMode.Test, ct, release);
        if (validation.Findings.Any(f => f.Severity == FindingSeverity.Error))
        {
            return Invalid(validation.Findings);
        }

        // Step 5: everything the document names, as values.
        var resolved = await resolver.ResolveAsync(reading.Document, nodes.Catalogue, scope, ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error!;
        }

        var (references, pins) = resolved.Value!;
        StoredVersion? latest = null;
        int? number = null;
        if (mode == PublicationMode.Publish)
        {
            latest = await LatestAsync(principal.Workspace, handle.Id, ct);
            if (latest is { } same && same.DocumentHash == draft.Hash && same.PinsHash == pins.Hash())
            {
                return new Prepared(handle, solution, design, draft, reading.Document, validation, pins, new CompilationResult([], []), null) { Unchanged = same };
            }

            number = (latest?.Number ?? 0) + 1;
        }

        // Step 6: the plans.
        IDesignCompiler compiler = reading.Document.Kind switch
        {
            CanvasKind.Agent => new AgentCompiler(),
            CanvasKind.Flow => new FlowCompiler(),
            _ => new TeamCompiler(),
        };
        var compiled = compiler.Compile(new CompilationInput
        {
            Workspace = principal.Workspace,
            SolutionSlug = solution,
            DesignSlug = design,
            Document = reading.Document,
            DocumentHash = draft.Hash,
            References = references,
            Nodes = nodes.Catalogue,
            Mode = mode,
            VersionNumber = number,
        });
        return compiled.HasErrors ? Invalid(compiled.Findings) : new Prepared(handle, solution, design, draft, reading.Document, validation, pins, compiled, number);
    }

    private async Task<Result<Committed>> CommitAsync(IReadOnlyList<Prepared> items, bool release, string? notes, (string Key, string Request)? idempotency, CancellationToken ct,
        LiveSwitch? live = null)
    {
        var principal = context.RequirePrincipal();
        var now = time.GetUtcNow();
        var releaseId = release ? Guid.CreateVersion7(now) : (Guid?)null;
        var plans = new List<(Prepared Item, Guid VersionId, List<PublishedArtefact> Artefacts, PublicationView View)>();
        foreach (var item in items)
        {
            var versionId = Guid.CreateVersion7(now);
            var artefacts = item.Compiled.Artefacts.Select(a => new PublishedArtefact(principal.Workspace, a.Ref)
            {
                Schema = a.Schema,
                Content = a.Content.ToArray(),
                ContentHash = Canonical.Hash(JsonNode.Parse(a.Content.Span)),
                DesignVersion = new DesignVersionId(versionId),
            }).ToList();
            var stored = new StoredVersion(versionId, item.Number!.Value, item.Draft.Hash, item.Pins.Hash(), item.Context is { } layer ? Views(layer) : [.. artefacts.Select(View)], now,
                item.Handle.Actor, notes, item.Pins.ToJson().ToJsonString())
            {
                Entry = item.Context is null ? null : new EntryView("context", item.Slug, item.Number!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            };
            plans.Add((item, versionId, artefacts, await ViewAsync(stored, unchanged: false, item.Validation.Findings, principal.Workspace, item.Handle.Id, ct)));
        }

        int? releaseNumber = null;
        try
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);

            // The designs, locked in identifier order, so that two releases over the same designs cannot deadlock.
            var ids = plans.Select(p => p.Item.Handle.Id).Order().ToArray();
            var latest = new Dictionary<Guid, int>();
            await using (var lockDesigns = tx.Command("SELECT id, coalesce(latest_version, 0) FROM prism_studio.designs WHERE id = ANY(@ids) AND deleted_at IS NULL ORDER BY id FOR UPDATE"))
            {
                lockDesigns.Parameters.AddWithValue("ids", ids);
                await using var reader = await lockDesigns.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    latest[reader.GetGuid(0)] = reader.GetInt32(1);
                }
            }

            if (latest.Count != ids.Length)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such solution or design.");
            }

            if (plans.Any(p => latest[p.Item.Handle.Id] != p.Item.Number - 1))
            {
                return StudioErrors.Create(StudioErrors.PublishConflict, "Another publication of this design came first; publish again.");
            }

            await using (var check = tx.Command("SELECT design_id, revision FROM prism_studio.drafts WHERE design_id = ANY(@ids)"))
            {
                check.Parameters.AddWithValue("ids", ids);
                await using var reader = await check.ExecuteReaderAsync(ct);
                var revisions = new Dictionary<Guid, long>();
                while (await reader.ReadAsync(ct))
                {
                    revisions[reader.GetGuid(0)] = reader.GetInt64(1);
                }

                if (plans.Any(p => !revisions.TryGetValue(p.Item.Handle.Id, out var revision) || revision != p.Item.Draft.Revision))
                {
                    return DraftChanged(null);
                }
            }

            if (releaseId is { } rid)
            {
                await using var insert = tx.Command("""
                    INSERT INTO prism_studio.releases (id, workspace_id, solution_id, number, notes, published_by, published_at)
                    SELECT @id, @w, @solution, coalesce(max(number), 0) + 1, @notes, @by, @at FROM prism_studio.releases WHERE solution_id = @solution
                    RETURNING number
                    """);
                insert.Parameters.AddWithValue("id", rid);
                insert.Parameters.AddWithValue("w", principal.Workspace.Value);
                insert.Parameters.AddWithValue("solution", plans[0].Item.Handle.SolutionId);
                insert.Parameters.AddWithValue("notes", (object?)notes ?? DBNull.Value);
                insert.Parameters.AddWithValue("by", plans[0].Item.Handle.Actor);
                insert.Parameters.AddWithValue("at", now);
                releaseNumber = (int)(await insert.ExecuteScalarAsync(ct))!;
            }

            var writer = new PostgreSqlArtifactWriter(source, time);
            foreach (var (item, versionId, artefacts, view) in plans)
            {
                await using (var insert = tx.Command("""
                    INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, notes, pins, artefacts, policy_version, studio_version,
                                                              release_id, published_by, published_at)
                    VALUES (@id, @w, @design, @number, @document, @hash, @notes, @pins, @artefacts, @policy, @studio, @release, @by, @at)
                    """))
                {
                    insert.Parameters.AddWithValue("id", versionId);
                    insert.Parameters.AddWithValue("w", principal.Workspace.Value);
                    insert.Parameters.AddWithValue("design", item.Handle.Id);
                    insert.Parameters.AddWithValue("number", item.Number!.Value);
                    insert.Parameters.Add(new NpgsqlParameter("document", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = item.Draft.Document });
                    insert.Parameters.AddWithValue("hash", item.Draft.Hash);
                    insert.Parameters.AddWithValue("notes", (object?)notes ?? DBNull.Value);
                    insert.Parameters.Add(new NpgsqlParameter("pins", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = item.Pins.ToJson().ToJsonString() });
                    insert.Parameters.Add(new NpgsqlParameter("artefacts", NpgsqlTypes.NpgsqlDbType.Jsonb)
                    {
                        // A context layer's version holds its templates' identities and pins; another kind's, the artefacts it compiled to.
                        Value = item.Context?.ToJson() ?? JsonSerializer.Serialize(item.Compiled.Artefacts.Select(a => a.Ref), PlanJson.Options),
                    });
                    insert.Parameters.AddWithValue("policy", item.Validation.PolicyVersion);
                    insert.Parameters.AddWithValue("studio", StudioVersion);
                    insert.Parameters.AddWithValue("release", (object?)releaseId ?? DBNull.Value);
                    insert.Parameters.AddWithValue("by", item.Handle.Actor);
                    insert.Parameters.AddWithValue("at", now);
                    await insert.ExecuteNonQueryAsync(ct);
                }

                foreach (var artefact in artefacts)
                {
                    await writer.AddAsync(tx, artefact, ct);
                }

                await using (var move = tx.Command("UPDATE prism_studio.designs SET latest_version = @number, updated_at = @at WHERE id = @id"))
                {
                    move.Parameters.AddWithValue("id", item.Handle.Id);
                    move.Parameters.AddWithValue("number", item.Number!.Value);
                    move.Parameters.AddWithValue("at", now);
                    await move.ExecuteNonQueryAsync(ct);
                }

                if (item.Context is null)
                {
                    await ScopeAppsAsync(tx, item.Handle.Id, artefacts, ct);
                }

                await FaultAsync("inside");
                await outbox.WriteAsync(tx, PublishedEvent, JsonSerializer.SerializeToElement(new
                {
                    design = item.Handle.Id,
                    solution = item.Solution,
                    slug = item.Slug,
                    version = versionId,
                    number = item.Number,
                    release = releaseId,
                    entry = view.Entry,
                }, Web), System.Diagnostics.Activity.Current?.Id, ct);
                await AuditAsync(tx, principal, item.Handle, versionId, item.Number!.Value, item.Pins, item.Validation.PolicyVersion, releaseId, now, ct);
            }

            // The apps to set live on the version, in this transaction: the version and every switch, or nothing.
            if (live is { } switches)
            {
                var changed = await liveApps!.ApplyAsync(tx.Transaction, plans[0].Item.Handle.Id, switches.Apps, plans[0].Item.Number!.Value, switches.Reason, switches.Requester, ct);
                if (!changed.IsSuccess)
                {
                    return changed.Error!;
                }

                plans[0] = (plans[0].Item, plans[0].VersionId, plans[0].Artefacts, plans[0].View with { Live = LiveViews(changed.Value!) });
                await FaultAsync("live");
            }

            if (idempotency is { } remember)
            {
                await RememberAsync(tx, principal.Workspace, plans[0].Item.Handle.Id, remember.Key, remember.Request, plans[0].View, now, ct);
            }

            await tx.CommitAsync(ct);
        }
        catch (ArtefactCollisionException collision)
        {
            return StudioErrors.Create(StudioErrors.PublishArtefactCollision,
                $"The artefact {collision.Message} exists with other content: a defect of the compiler, never a race.");
        }
        catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
            or PostgresErrorCodes.UniqueViolation)
        {
            return StudioErrors.Create(StudioErrors.PublishConflict, "Another publication of this design came first; publish again.");
        }

        return new Committed(releaseId, releaseNumber, [.. plans.Select(p => p.View)]);
    }

    // The datasets an app's principal may read (T10.5; L07, section 8): those of the context layers the design's version uses, written on the apps of
    // the design with the version, so that an embedded visitor or a key retrieves within them and no further. An agent's knowledge, and since T10.6
    // a flow's retrieval and answer nodes and its tool nodes of the source context, wherever in the flow they are.
    private static async Task ScopeAppsAsync(StudioTransaction tx, Guid design, IReadOnlyList<PublishedArtefact> artefacts, CancellationToken ct)
    {
        var datasets = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var artefact in artefacts.Where(a => a.Schema == AgentPlan.Schema))
        {
            foreach (var entry in AgentPlanReader.Read(artefact.Content.Span).Context.Where(c => c.Kind == "knowledge"))
            {
                datasets.UnionWith(entry.Datasets);
            }
        }

        foreach (var artefact in artefacts.Where(a => a.Schema == FlowPlan.Schema))
        {
            FlowDatasets(FlowPlanReader.Read(artefact.Content.Span).Graph, datasets);
        }

        await using var scope = tx.Command("""
            UPDATE prism_studio.apps SET app_principal_scope = @scope WHERE design_id = @design AND app_principal_scope IS DISTINCT FROM @scope
            """);
        scope.Parameters.AddWithValue("design", design);
        scope.Parameters.Add(new NpgsqlParameter("scope", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = datasets.Count == 0 ? "{}" : JsonSerializer.Serialize(new { datasets }) });
        await scope.ExecuteNonQueryAsync(ct);
    }

    // The datasets a flow's graph reads: its retrieval and answer nodes', and its context tools', in its containers' bodies too.
    private static void FlowDatasets(FlowPlanGraph graph, SortedSet<string> datasets)
    {
        foreach (var node in graph.Nodes)
        {
            var config = node.Config;
            if (node.Type is "retrieval" or "answer")
            {
                datasets.UnionWith(Strings(config, "datasets"));
            }
            else if (node.Type == "tool" && config.ValueKind == JsonValueKind.Object && config.TryGetProperty("tool", out var tool)
                     && tool.TryGetProperty("source", out var source) && source.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String
                     && kind.GetString() == "context" && source.TryGetProperty("settings", out var settings))
            {
                datasets.UnionWith(Strings(settings, "datasets"));
            }

            if (node.Body is { } body)
            {
                FlowDatasets(body, datasets);
            }
        }

        static IEnumerable<string> Strings(JsonElement value, string property) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var items) && items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!)
                : [];
    }

    // A request that names apps to set live is another request than one that names none, or others; one that names none hashes as it always did.
    private static string RequestHash(Guid design, PublishBody body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{design:N}\n{body.DraftHash}\n{body.Notes}"
            + (LiveNames(body) is { Count: > 0 } named ? "\nlive:" + string.Join(',', named.Order(StringComparer.Ordinal)) : string.Empty))));

    private static ArtefactView View(PublishedArtefact artefact) =>
        new(artefact.Ref.Kind == ArtefactKind.Workflow ? "workflow" : "agent", artefact.Ref.Name, artefact.Ref.Version, artefact.ContentHash);

    // A context layer's templates, as a version's artefacts are shown: the kind of each template, its name, and its identity as version and hash.
    private static List<ArtefactView> Views(ContextArtefacts layer) => [.. layer.Templates.Select(t => new ArtefactView(t.Kind + "-template", t.Name, t.Identity, t.Identity))];

    private static Error Rejected(IReadOnlyList<Finding> findings, Error? from = null) =>
        StudioErrors.Create(StudioErrors.ContextRejected, from?.Message ?? "Prism-RAG refuses templates of the context layer.") with
        {
            Fields = [.. findings.Where(f => f.Severity == FindingSeverity.Error).Select(f => new FieldError(f.Pointer, f.Code, RuleCatalogue.Render(f)))],
            Details = from?.Details ?? new Dictionary<string, string>(),
        };

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    private static Error DraftChanged(string? current) =>
        StudioErrors.Create(StudioErrors.DesignDraftChanged, "The draft was changed since it was read; reload it and publish again.") with
        {
            Details = current is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["currentHash"] = current },
        };

    private static Error Invalid(IReadOnlyList<Finding> findings) =>
        StudioErrors.Create(StudioErrors.DesignInvalid, "The design has findings that block its publication.") with
        {
            Fields = [.. findings.Where(f => f.Severity == FindingSeverity.Error).Select(f => new FieldError(f.Pointer, f.Code, RuleCatalogue.Render(f)))],
        };

    private async ValueTask FaultAsync(string step)
    {
        if (Fault is { } fault)
        {
            await fault(step);
        }
    }

    private async Task<StoredVersion?> LatestAsync(WorkspaceId workspace, Guid design, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT v.id, v.number, v.document_hash, v.pins, v.artefacts, v.published_at, v.published_by, v.notes
              FROM prism_studio.designs d JOIN prism_studio.design_versions v ON v.design_id = d.id AND v.number = d.latest_version
             WHERE d.id = @id
            """);
        read.Parameters.AddWithValue("id", design);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var stored = reader.GetString(4);
        var pinsJson = reader.GetString(3);
        var (versionId, number, hash) = (reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2));
        var (at, by, notes) = (reader.GetFieldValue<DateTimeOffset>(5), reader.GetGuid(6), reader.IsDBNull(7) ? null : reader.GetString(7));
        await reader.DisposeAsync();
        if (ContextArtefacts.Read(stored) is { } layer)
        {
            return new StoredVersion(versionId, number, hash, Pins.Read(pinsJson).Hash(), Views(layer), at, by, notes, pinsJson)
            {
                Entry = new EntryView("context", (await SlugAsync(tx, design, ct)) ?? string.Empty, number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            };
        }

        var refs = JsonSerializer.Deserialize<List<ArtefactRef>>(stored, PlanJson.Options) ?? [];
        var hashes = await HashesAsync(tx, refs, ct);
        return new StoredVersion(versionId, number, hash, Pins.Read(pinsJson).Hash(),
            [.. refs.Select(r => new ArtefactView(r.Kind == ArtefactKind.Workflow ? "workflow" : "agent", r.Name, r.Version, hashes.GetValueOrDefault(r, string.Empty)))],
            at, by, notes, pinsJson);
    }

    private static async Task<string?> SlugAsync(StudioTransaction tx, Guid design, CancellationToken ct)
    {
        await using var read = tx.Command("SELECT slug FROM prism_studio.designs WHERE id = @id");
        read.Parameters.AddWithValue("id", design);
        return await read.ExecuteScalarAsync(ct) as string;
    }

    private static async Task<Dictionary<ArtefactRef, string>> HashesAsync(StudioTransaction tx, IReadOnlyList<ArtefactRef> refs, CancellationToken ct)
    {
        var hashes = new Dictionary<ArtefactRef, string>();
        foreach (var r in refs)
        {
            await using var read = tx.Command("SELECT content_hash FROM prism_studio.published_artefacts WHERE workspace_id = prism_studio.current_workspace() AND kind = @k AND name = @n AND version = @v");
            read.Parameters.AddWithValue("k", r.Kind == ArtefactKind.Workflow ? "workflow" : "agent");
            read.Parameters.AddWithValue("n", r.Name);
            read.Parameters.AddWithValue("v", r.Version);
            if (await read.ExecuteScalarAsync(ct) is string hash)
            {
                hashes[r] = hash;
            }
        }

        return hashes;
    }

    private async Task<PublicationView> ViewAsync(StoredVersion version, bool unchanged, IReadOnlyList<Finding> findings, WorkspaceId workspace, Guid design,
        CancellationToken ct)
    {
        var people = await directory.FindAsync([version.PublishedBy], ct);
        var name = people.TryGetValue(version.PublishedBy, out var person) ? person.Name : "Someone";
        var entry = version.Entry ?? new EntryView(version.Artefacts[0].Kind, version.Artefacts[0].Name, version.Artefacts[0].Version);
        return new PublicationView(
            new VersionView(version.Id, version.Number, version.DocumentHash, version.PublishedAt, new PublisherView(version.PublishedBy.ToString("D"), name)) { Notes = version.Notes },
            unchanged,
            entry,
            version.Artefacts,
            JsonElement.Parse(version.Pins),
            [.. findings.Where(f => f.Severity != FindingSeverity.Error).Select(f => new WarningView(f.Code, f.Severity.ToString().ToLowerInvariant(), RuleCatalogue.Render(f))
            {
                NodeId = f.NodeId,
                Pointer = f.Pointer,
            })],
            await LiveInAsync(workspace, design, ct));
    }

    private async Task<IReadOnlyList<string>> LiveInAsync(WorkspaceId workspace, Guid design, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT slug FROM prism_studio.apps WHERE design_id = @design ORDER BY slug");
        read.Parameters.AddWithValue("design", design);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var apps = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            apps.Add(reader.GetString(0));
        }

        return apps;
    }

    private static async Task AuditAsync(StudioTransaction tx, Principal principal, DesignHandle design, Guid version, int number, Pins pins, int policyVersion,
        Guid? release, DateTimeOffset at, CancellationToken ct)
    {
        var (kind, actor) = AuditActors.Of(principal);
        var entry = new AuditEntry(kind, actor, PublishedEvent, "design", design.Id.ToString("D"), "success", at)
        {
            Details = new Dictionary<string, string>
            {
                ["version"] = version.ToString("D"),
                ["number"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["pins"] = pins.Hash(),
                ["policyVersion"] = policyVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        };
        if (release is { } r)
        {
            entry = entry with { Details = new Dictionary<string, string>(entry.Details) { ["release"] = r.ToString("D") } };
        }

        await using var insert = tx.Command("INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at) VALUES (@w, @entry, @at)");
        insert.Parameters.AddWithValue("w", principal.Workspace.Value);
        insert.Parameters.Add(new NpgsqlParameter("entry", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(entry, OutboxAuditor.Json) });
        insert.Parameters.AddWithValue("at", at);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private async Task<Result<PublicationView>?> StoredAsync(WorkspaceId workspace, Guid design, string key, string request, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT request_hash, response FROM prism_studio.idempotency_records WHERE workspace_id = prism_studio.current_workspace() AND scope = @scope AND key = @key AND expires_at > now()
            """);
        read.Parameters.AddWithValue("scope", "publish:" + design.ToString("N"));
        read.Parameters.AddWithValue("key", key);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return reader.GetString(0) == request
            ? JsonSerializer.Deserialize<PublicationView>(reader.GetString(1), Web)!
            : new Error("studio.idempotency.mismatch", "The idempotency key was used for a different request.", ErrorKind.Conflict);
    }

    private static async Task RememberAsync(StudioTransaction tx, WorkspaceId workspace, Guid design, string key, string request, PublicationView view, DateTimeOffset at,
        CancellationToken ct)
    {
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.idempotency_records (workspace_id, scope, key, request_hash, response, created_at, expires_at)
            VALUES (@w, @scope, @key, @request, @response, @at, @expires)
            """);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("scope", "publish:" + design.ToString("N"));
        insert.Parameters.AddWithValue("key", key);
        insert.Parameters.AddWithValue("request", request);
        insert.Parameters.Add(new NpgsqlParameter("response", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(view, Web) });
        insert.Parameters.AddWithValue("at", at);
        insert.Parameters.AddWithValue("expires", at + TimeSpan.FromDays(1));
        await insert.ExecuteNonQueryAsync(ct);
    }

    private sealed record Prepared(DesignHandle Handle, string Solution, string Slug, DraftSnapshot Draft, CanvasDocument Document, DesignValidation Validation, Pins Pins,
        CompilationResult Compiled, int? Number)
    {
        public StoredVersion? Unchanged { get; init; }

        /// <summary>For a context layer, what step 7 stored in Prism-RAG, which its version records.</summary>
        public ContextArtefacts? Context { get; init; }
    }

    private sealed record Committed(Guid? Release, int? ReleaseNumber, IReadOnlyList<PublicationView> Views);

    private sealed record LiveSwitch(IReadOnlyList<PublicationLiveApp> Apps, string? Reason, PublicationLiveRequester? Requester);

    private sealed record StoredVersion(Guid Id, int Number, string DocumentHash, string PinsHash, IReadOnlyList<ArtefactView> Artefacts, DateTimeOffset PublishedAt,
        Guid PublishedBy, string? Notes, string Pins)
    {
        /// <summary>What a context layer's version is shown as running: the layer itself; null for an artefact's version.</summary>
        public EntryView? Entry { get; init; }
    }
}
