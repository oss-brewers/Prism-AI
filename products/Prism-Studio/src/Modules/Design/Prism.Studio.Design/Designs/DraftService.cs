using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Npgsql;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Catalogue;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Design.Designs;

/// <summary>An event of a draft, for a second person who has the canvas open (L09, section 5).</summary>
/// <param name="Type"><c>draft.saved</c>, <c>draft.locked</c> or <c>draft.unlocked</c>.</param>
/// <param name="Data">What happened.</param>
public sealed record DraftEvent(string Type, object Data);

/// <summary>A draft's event as one host tells the others.</summary>
/// <param name="Origin">The host that published it.</param>
/// <param name="Design">The design.</param>
/// <param name="Type">The event's type.</param>
/// <param name="Data">Its data.</param>
internal sealed record DraftNotice(Guid Origin, Guid Design, string Type, JsonElement Data);

/// <summary>The events of drafts, by design, to the streams open on this host, and through PostgreSQL's notifications to those open on the other
/// hosts (<see cref="DraftEventListener"/>), so that a draft saved through one host reaches the editors connected to another.</summary>
public sealed class DraftEvents(StudioDataSource? source = null)
{
    /// <summary>The notification channel the hosts share.</summary>
    public const string NotificationChannel = "prism_studio_drafts";

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Channel<DraftEvent>>> _streams = new();

    /// <summary>This host's identity in the notifications, so that it does not deliver its own twice.</summary>
    public Guid Origin { get; } = Guid.NewGuid();

    /// <summary>Opens a stream of a design's events; dispose the subscription to close it.</summary>
    public (ChannelReader<DraftEvent> Reader, IDisposable Subscription) Subscribe(Guid design)
    {
        var channel = Channel.CreateBounded<DraftEvent>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
        var id = Guid.NewGuid();
        _streams.GetOrAdd(design, _ => new ConcurrentDictionary<Guid, Channel<DraftEvent>>())[id] = channel;
        return (channel.Reader, new Unsubscribe(() =>
        {
            if (_streams.TryGetValue(design, out var streams))
            {
                streams.TryRemove(id, out _);
            }

            channel.Writer.TryComplete();
        }));
    }

    /// <summary>Tells every stream of a design on this host, then the other hosts. A notification that cannot be sent is lost for the other hosts'
    /// editors only; the save it reports stands, and their next read shows it.</summary>
    public async Task PublishAsync(Guid design, DraftEvent item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        Deliver(design, item);
        if (source is null)
        {
            return;
        }

        try
        {
            await using var connection = await source.Inner.OpenConnectionAsync(ct);
            await using var notify = new NpgsqlCommand("SELECT pg_notify(@channel, @payload)", connection);
            notify.Parameters.AddWithValue("channel", NotificationChannel);
            notify.Parameters.AddWithValue("payload", JsonSerializer.Serialize(new DraftNotice(Origin, design, item.Type, JsonSerializer.SerializeToElement(item.Data))));
            await notify.ExecuteNonQueryAsync(ct);
        }
        catch (NpgsqlException)
        {
            // The other hosts' editors miss this event; they read the draft again when they next save or reconnect.
        }
    }

    /// <summary>Takes a notification of another host's event and tells this host's streams; its own are left out.</summary>
    public void Received(string payload)
    {
        if (JsonSerializer.Deserialize<DraftNotice>(payload) is { } notice && notice.Origin != Origin && notice.Type is { Length: > 0 } type)
        {
            Deliver(notice.Design, new DraftEvent(type, notice.Data));
        }
    }

    /// <summary>Tells every stream of a design on this host.</summary>
    public void Deliver(Guid design, DraftEvent item)
    {
        if (_streams.TryGetValue(design, out var streams))
        {
            foreach (var channel in streams.Values)
            {
                channel.Writer.TryWrite(item);
            }
        }
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

/// <summary>Drafts (T5.6; L09, sections 2.1, 2.2 and 5): read, saved as they are edited against the hash they were based on, never silently
/// overwritten, locked by one person at a time, validated by the server with the findings kept for the hash they are for, and their history.</summary>
public sealed class DraftService(StudioDataSource source, IWorkspaceContext context, SolutionService solutions, INodeCatalogueProvider nodes,
    ICapabilityReader capabilities, IPolicyReader policies, DraftEvents events, TimeProvider time, IEnumerable<ICatalogueIndexReader> catalogues,
    IEnumerable<IContextLayerCheck> layerChecks)
{
    private readonly ICatalogueIndexReader? _catalogue = catalogues.FirstOrDefault();
    private readonly IContextLayerCheck? _layerCheck = layerChecks.FirstOrDefault();

    /// <summary>How long a lock lasts unless it is renewed.</summary>
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(2);

    /// <summary>The largest document a draft holds, in canonical form (CNV-104's 2 MB).</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A design's draft. A stored document of schema 1.0 is answered upgraded, with <c>upgradedFrom</c>; it is written back at the next save.</summary>
    public async Task<Result<DraftView>> GetAsync(string solution, string design, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        return await ReadAsync(tx, found.Value, forUpdate: false, ct) is { } draft ? await ViewAsync(found.Value, draft, ct) : SolutionService.NotFound();
    }

    /// <summary>Saves a draft against the hash it was based on (L09, section 2.1).</summary>
    public async Task<SaveOutcome> SaveAsync(string solution, string design, DraftBody? body, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return new SaveOutcome(found.Error);
        }

        if (body?.Document is not { } sent || body.BaseHash is not { Length: > 0 } baseHash)
        {
            return new SaveOutcome(Field("document", "A save sends the document and the hash it was based on."));
        }

        var reading = CanvasReader.Read(JsonNode.Parse(sent.GetRawText()));
        if (!reading.IsReadable)
        {
            return new SaveOutcome(new Error(StudioErrors.DesignUnreadable, reading.Problem.Message, ErrorKind.Unprocessable)
            {
                Fields = [new FieldError("document" + reading.Problem.Pointer, reading.Problem.Code, reading.Problem.Message)],
            });
        }

        if (reading.Document.Kind != found.Value.Kind)
        {
            return new SaveOutcome(new Error(StudioErrors.DesignUnreadable, $"The document is a {CanvasSchema.Name(reading.Document.Kind)}; this design is a {CanvasSchema.Name(found.Value.Kind)}.", ErrorKind.Unprocessable));
        }

        var stored = reading.Json;
        if (Canonical.Bytes(stored, CanonicalForm.CanvasDocument).Length > MaxBytes)
        {
            return new SaveOutcome(new Error(StudioErrors.DesignTooLarge, "The document is larger than 2 MB in canonical form.", ErrorKind.TooLarge));
        }

        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        var hash = CanvasWriter.Hash(stored);
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        if (await ReadAsync(tx, found.Value, forUpdate: true, ct) is not { } current)
        {
            return new SaveOutcome(SolutionService.NotFound());
        }

        if (current.LockHolder is { } holder && holder != by && current.LockUntil > now)
        {
            return new SaveOutcome(new Error(StudioErrors.DesignLocked, "Another person is editing this design.", ErrorKind.Locked));
        }

        if (!string.Equals(current.Hash, baseHash, StringComparison.Ordinal) && !string.Equals(current.UpgradedHash, baseHash, StringComparison.Ordinal))
        {
            return new SaveOutcome(new Error(StudioErrors.DesignDraftChanged, "The draft was changed by someone else.", ErrorKind.Conflict))
            {
                Current = await ViewAsync(found.Value, current, ct),
            };
        }

        await using (var update = tx.Command("""
            UPDATE prism_studio.drafts SET document = @document, document_hash = @hash, revision = revision + 1, updated_by = @by, updated_at = @now
             WHERE design_id = @id RETURNING revision
            """))
        {
            update.Parameters.AddWithValue("id", found.Value.Id);
            update.Parameters.Add(new NpgsqlParameter("document", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = stored.ToJsonString() });
            update.Parameters.AddWithValue("hash", hash);
            update.Parameters.AddWithValue("by", by);
            update.Parameters.AddWithValue("now", now);
            current = current with { Revision = (long)(await update.ExecuteScalarAsync(ct))! };
        }

        // The history keeps the save that crosses a minute, for 30 days.
        await using (var history = tx.Command("""
            INSERT INTO prism_studio.draft_history (design_id, revision, workspace_id, document, document_hash, saved_by, saved_at)
            SELECT @id, @revision, @w, @document, @hash, @by, @now
             WHERE NOT EXISTS (SELECT 1 FROM prism_studio.draft_history WHERE design_id = @id AND saved_at > @now - interval '1 minute');
            DELETE FROM prism_studio.draft_history WHERE design_id = @id AND saved_at < @now - interval '30 days';
            """))
        {
            history.Parameters.AddWithValue("id", found.Value.Id);
            history.Parameters.AddWithValue("revision", current.Revision);
            history.Parameters.AddWithValue("w", principal.Workspace.Value);
            history.Parameters.Add(new NpgsqlParameter("document", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = stored.ToJsonString() });
            history.Parameters.AddWithValue("hash", hash);
            history.Parameters.AddWithValue("by", by);
            history.Parameters.AddWithValue("now", now);
            await history.ExecuteNonQueryAsync(ct);
        }

        // An upgraded 1.0 document names designs the solution does not have yet: they are created in this transaction.
        var created = new List<string>();
        foreach (var pending in reading.Upgrade?.PendingDesigns ?? [])
        {
            var made = await solutions.InsertDesignAsync(principal, found.Value.SolutionRow, pending.Kind, pending.Slug, pending.Name,
                JsonSerializer.SerializeToElement(pending.Document), ct, tx);
            if (!made.IsSuccess)
            {
                return new SaveOutcome(made.Error);
            }

            created.Add(pending.Slug);
        }

        await tx.CommitAsync(ct);
        await events.PublishAsync(found.Value.Id, new DraftEvent("draft.saved", new { revision = current.Revision, documentHash = hash, by = by.ToString("D") }), ct);
        return new SaveOutcome(new DraftSavedView(current.Revision, hash, now)) { Created = created };
    }

    /// <summary>Validates the saved draft, keeping the findings for its hash; or a document sent, without saving it (L09, section 2.2).</summary>
    public async Task<Result<ValidationResultView>> ValidateAsync(string solution, string design, ValidateBody? body, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        JsonNode document;
        var store = body?.Document is null;
        if (body?.Document is { } sent)
        {
            document = JsonNode.Parse(sent.GetRawText())!;
        }
        else
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);
            if (await ReadAsync(tx, found.Value, forUpdate: false, ct) is not { } draft)
            {
                return SolutionService.NotFound();
            }

            if (body?.BaseHash is { Length: > 0 } baseHash && baseHash != draft.Hash && baseHash != draft.UpgradedHash)
            {
                return new Error(StudioErrors.DesignDraftChanged, "The draft was changed by someone else.", ErrorKind.Conflict);
            }

            document = draft.Document;
        }

        var listing = _catalogue is null ? null : await _catalogue.ListAsync(ct);
        var validation = await ContextAsync(found.Value, ct, listing: listing, document: document);
        var report = ValidationTelemetry.Validate(document, validation, "draft");
        var hash = report.DocumentHash ?? string.Empty;
        var findings = report.Findings.Select(Finding).ToList();

        // Pass 7, for a context layer that passes the others: its templates as Prism-RAG judges them, as warnings on the nodes they came from (T10.3).
        int[] passes = [1, 2, 3, 4, 5, 6];
        if (found.Value.Kind == CanvasKind.Context && !report.HasErrors && _layerCheck is { Installed: true } check && CanvasReader.Read(document) is { IsReadable: true } reading)
        {
            findings.AddRange((await check.CheckAsync(principal, reading.Document, found.Value.Slug, validation.Nodes, PublicationStage.Draft, ct)).Select(Finding));
            passes = [.. passes, 7];
        }

        if (store && hash.Length == 64)
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);
            await using var keep = tx.Command("UPDATE prism_studio.drafts SET findings = @findings, findings_hash = @hash WHERE design_id = @id AND document_hash = @hash");
            keep.Parameters.AddWithValue("id", found.Value.Id);
            keep.Parameters.Add(new NpgsqlParameter("findings", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(findings, Json) });
            keep.Parameters.AddWithValue("hash", hash);
            await keep.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var counts = new FindingCounts(findings.Count(f => f.Severity == "error"), findings.Count(f => f.Severity == "warning"), findings.Count(f => f.Severity == "info"));
        return new ValidationResultView(hash, passes, counts, findings) { Newer = await NewerAsync(found.Value, listing, ct) };
    }

    // The catalogue items the latest version pinned whose registration has changed since: the draft, published again, would use the newer one.
    private async Task<IReadOnlyList<NewerRegistrationView>> NewerAsync(DesignRow design, CatalogueListing? listing, CancellationToken ct)
    {
        if (listing is null || design.Latest is not { } latest)
        {
            return [];
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        await using var read = tx.Command("SELECT pins FROM prism_studio.design_versions WHERE design_id = @id AND number = @number");
        read.Parameters.AddWithValue("id", design.Id);
        read.Parameters.AddWithValue("number", latest);
        if (await read.ExecuteScalarAsync(ct) is not string pins || JsonNode.Parse(pins)?["tools"] is not JsonObject tools)
        {
            return [];
        }

        var newer = new List<NewerRegistrationView>();
        foreach (var (slug, pinned) in tools.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var was = pinned?.GetValue<string>();
            if (listing.Items.FirstOrDefault(i => i.Kind == "tool" && i.Slug == slug) is { Hash: { } now } && was is not null && now != was)
            {
                newer.Add(new NewerRegistrationView("tool", slug, was, now, latest));
            }
        }

        return newer;
    }

    /// <summary>Takes or renews the draft's lock; an administrator may take it over from another person.</summary>
    public async Task<Result<DraftLockView>> LockAsync(string solution, string design, LockBody? body, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        if (await ReadAsync(tx, found.Value, forUpdate: true, ct) is not { } current)
        {
            return SolutionService.NotFound();
        }

        if (current.LockHolder is { } holder && holder != by && current.LockUntil > now && !(body?.TakeOver == true && context.Holds(Permission.EditAny)))
        {
            return new Error(StudioErrors.DesignLocked, "Another person is editing this design.", ErrorKind.Locked);
        }

        var until = now + LockTime;
        await using (var take = tx.Command("UPDATE prism_studio.drafts SET lock_holder = @by, lock_until = @until WHERE design_id = @id"))
        {
            take.Parameters.AddWithValue("id", found.Value.Id);
            take.Parameters.AddWithValue("by", by);
            take.Parameters.AddWithValue("until", until);
            await take.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        await events.PublishAsync(found.Value.Id, new DraftEvent("draft.locked", new { by = by.ToString("D"), until }), ct);
        var names = await solutions.NamesAsync([by], ct);
        return new DraftLockView(SolutionService.Person(by, names), until, Mine: true);
    }

    /// <summary>Releases the lock the caller holds; an administrator may release another's.</summary>
    public async Task<Result<bool>> UnlockAsync(string solution, string design, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var release = tx.Command("UPDATE prism_studio.drafts SET lock_holder = NULL, lock_until = NULL WHERE design_id = @id AND (lock_holder = @by OR @any)"))
        {
            release.Parameters.AddWithValue("id", found.Value.Id);
            release.Parameters.AddWithValue("by", by);
            release.Parameters.AddWithValue("any", context.Holds(Permission.EditAny));
            if (await release.ExecuteNonQueryAsync(ct) == 0)
            {
                return new Error(StudioErrors.DesignLocked, "The lock is another person's.", ErrorKind.Locked);
            }
        }

        await tx.CommitAsync(ct);
        await events.PublishAsync(found.Value.Id, new DraftEvent("draft.unlocked", new { by = by.ToString("D") }), ct);
        return true;
    }

    /// <summary>The draft's history, newest first.</summary>
    public async Task<Result<Page<DraftHistoryView>>> HistoryAsync(string solution, string design, int limit, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var rows = new List<(long Revision, string Hash, DateTimeOffset At, Guid By)>();
        await using (var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct))
        {
            await using var read = tx.Command("SELECT revision, document_hash, saved_at, saved_by FROM prism_studio.draft_history WHERE design_id = @id ORDER BY revision DESC LIMIT @limit");
            read.Parameters.AddWithValue("id", found.Value.Id);
            read.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetGuid(3)));
            }
        }

        var names = await solutions.NamesAsync([.. rows.Select(r => r.By)], ct);
        return new Page<DraftHistoryView>([.. rows.Select(r => new DraftHistoryView(r.Revision, r.Hash, r.At, SolutionService.Person(r.By, names)))]);
    }

    /// <summary>One save of the draft's history, with its document: what the canvas opens to look at an earlier save, to compare it with the draft
    /// and to restore it, by saving it as the draft. Whoever may read the design reads its saves; a save the history no longer keeps is not
    /// found. A stored document of an older schema is answered upgraded, with <c>upgradedFrom</c> and the hash of what is answered.</summary>
    public async Task<Result<DraftHistoryEntryView>> HistoryEntryAsync(string solution, string design, long revision, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        JsonNode document;
        string hash;
        DateTimeOffset at;
        Guid by;
        await using (var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct))
        {
            await using var read = tx.Command("SELECT document, document_hash, saved_at, saved_by FROM prism_studio.draft_history WHERE design_id = @id AND revision = @revision");
            read.Parameters.AddWithValue("id", found.Value.Id);
            read.Parameters.AddWithValue("revision", revision);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return StudioErrors.Create(StudioErrors.NotFound, "The draft's history has no such save.");
            }

            (document, hash, at, by) = (JsonNode.Parse(reader.GetString(0))!, reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetGuid(3));
        }

        string? upgradedFrom = null;
        if (document["schemaVersion"] is JsonValue v && v.TryGetValue<string>(out var version) && version != CanvasDocument.CurrentSchemaVersion
            && CanvasUpgrade.ToCurrent(document) is { Document: { } upgraded })
        {
            (document, hash, upgradedFrom) = (upgraded, CanvasWriter.Hash(upgraded), version);
        }

        var names = await solutions.NamesAsync([by], ct);
        return new DraftHistoryEntryView(revision, hash, at, SolutionService.Person(by, names), found.Value.Kind, JsonSerializer.SerializeToElement(document)) { UpgradedFrom = upgradedFrom };
    }

    /// <summary>The design a stream of events is for, when the caller may read it.</summary>
    public async Task<Result<Guid>> StreamableAsync(string solution, string design, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        return found.IsSuccess ? found.Value.Id : found.Error;
    }

    internal async Task<ValidationContext> ContextAsync(DesignRow design, CancellationToken ct, PublicationStage stage = PublicationStage.Draft, CatalogueListing? listing = null,
        JsonNode? document = null)
    {
        listing ??= _catalogue is null ? null : await _catalogue.ListAsync(ct);
        var caps = await capabilities.ReadAsync(ct);
        var principal = context.RequirePrincipal();
        var catalogue = await NodesForAsync(principal, document, ct);
        var designs = await solutions.DesignsOfAsync(principal.Workspace, design.SolutionRow, ct);
        var documents = await DocumentsAsync(principal.Workspace, [.. designs.Select(d => d.Id)], ct);
        var index = new SolutionIndex
        {
            Current = design.Slug,
            ServedByApi = await ServedByApiAsync(principal.Workspace, design.Id, ct),
            Designs = designs.ToDictionary(d => d.Slug, d => new SolutionDesign(d.Slug, d.Kind)
            {
                Published = d.Latest is not null,
                References = documents.TryGetValue(d.Id, out var doc) ? DesignReferences.Of(doc, catalogue) : [],
                Binding = d.Kind == CanvasKind.Context && documents.TryGetValue(d.Id, out var layer) && layer["settings"]?["binding"] is JsonValue b && b.TryGetValue<string>(out var binding) ? binding : null,
            }, StringComparer.Ordinal),
        };
        return new ValidationContext
        {
            Nodes = catalogue,
            Capabilities = caps.Deployment,
            WorkspaceCapabilities = caps.Workspace,
            Solution = index,
            Catalogue = listing is null ? null : Index(listing),
            Policy = new PolicyJudge(await policies.GetEffectiveAsync(ct)),
            Stage = stage,
        };
    }

    // A context layer's node types are those its binding's Prism-RAG offers (T10.2), so that its structure and configuration are checked against
    // them. When Prism-RAG cannot be asked, Studio's own descriptors check what they can, and pass 7 says the rest at publication.
    private async ValueTask<NodeCatalogue> NodesForAsync(Principal principal, JsonNode? document, CancellationToken ct)
    {
        if (document?["kind"] is not JsonValue kind || !kind.TryGetValue<string>(out var name) || name != "context"
            || document["settings"]?["binding"] is not JsonValue value || !value.TryGetValue<string>(out var binding) || binding.Length == 0)
        {
            return nodes.Catalogue;
        }

        try
        {
            return await nodes.CatalogueForAsync(principal, binding, ct);
        }
        catch (PlaneException)
        {
            return nodes.Catalogue;
        }
    }

    private static CatalogueIndex Index(CatalogueListing listing) => new()
    {
        Kinds = listing.Kinds,
        Secrets = listing.Secrets,
        Items = [.. listing.Items.Select(i => new CatalogueItem(i.Kind, i.Slug)
        {
            Usable = i.Usable,
            ModelNames = i.ModelNames,
            Risk = i.Risk,
            Host = i.Host,
            Credential = i.CredentialKind,
            DefaultCredential = i.DefaultCredential,
        })],
    };

    // Whether an app of kind api serves the design (CNV-511, T9.5).
    private async Task<bool> ServedByApiAsync(WorkspaceId workspace, Guid design, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.apps WHERE design_id = @id AND kind = 'api')");
        read.Parameters.AddWithValue("id", design);
        return await read.ExecuteScalarAsync(ct) is true;
    }

    private async Task<Dictionary<Guid, JsonNode>> DocumentsAsync(WorkspaceId workspace, Guid[] designs, CancellationToken ct)
    {
        var documents = new Dictionary<Guid, JsonNode>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT design_id, document FROM prism_studio.drafts WHERE design_id = ANY(@ids)");
        read.Parameters.AddWithValue("ids", designs);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            documents[reader.GetGuid(0)] = JsonNode.Parse(reader.GetString(1))!;
        }

        return documents;
    }

    internal sealed record DraftRow(JsonNode Document, string Hash, long Revision, Guid UpdatedBy, DateTimeOffset UpdatedAt, Guid? LockHolder, DateTimeOffset? LockUntil,
        string? FindingsJson, string? FindingsHash)
    {
        public string? UpgradedFrom { get; init; }

        public string? UpgradedHash { get; init; }
    }

    private static Task<DraftRow?> ReadAsync(StudioTransaction tx, DesignRow design, bool forUpdate, CancellationToken ct) => ReadAsync(tx, design.Id, forUpdate, ct);

    internal static async Task<DraftRow?> ReadAsync(StudioTransaction tx, Guid design, bool forUpdate, CancellationToken ct)
    {
        await using var read = tx.Command("""
            SELECT document, document_hash, revision, updated_by, updated_at, lock_holder, lock_until, findings, findings_hash FROM prism_studio.drafts WHERE design_id = @id
            """ + (forUpdate ? " FOR UPDATE" : string.Empty));
        read.Parameters.AddWithValue("id", design);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var row = new DraftRow(JsonNode.Parse(reader.GetString(0))!, reader.GetString(1), reader.GetInt64(2), reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8));

        // A stored 1.0 draft is answered as 2.0; the hash a client bases its next save on is the upgraded document's.
        if (row.Document["schemaVersion"] is JsonValue v && v.TryGetValue<string>(out var version) && version != CanvasDocument.CurrentSchemaVersion
            && CanvasUpgrade.ToCurrent(row.Document) is { Document: { } upgraded })
        {
            return row with { Document = upgraded, UpgradedFrom = version, UpgradedHash = CanvasWriter.Hash(upgraded) };
        }

        return row;
    }

    private async Task<DraftView> ViewAsync(DesignRow design, DraftRow draft, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var me = People.IdOf(principal);
        var now = time.GetUtcNow();
        var ids = new List<Guid> { draft.UpdatedBy };
        if (draft.LockHolder is { } holder)
        {
            ids.Add(holder);
        }

        var names = await solutions.NamesAsync(ids, ct);
        var hash = draft.UpgradedHash ?? draft.Hash;
        var findings = draft.FindingsJson is { } json && draft.FindingsHash == hash
            ? JsonSerializer.Deserialize<List<FindingView>>(json, Json) ?? []
            : [];
        return new DraftView(design.Id, design.Kind, draft.Revision, hash, JsonSerializer.SerializeToElement(draft.Document), new DraftFindingsView(draft.FindingsHash == hash ? hash : null, findings),
            SolutionService.Person(draft.UpdatedBy, names), draft.UpdatedAt)
        {
            UpgradedFrom = draft.UpgradedFrom,
            Lock = draft.LockHolder is { } h && draft.LockUntil > now ? new DraftLockView(SolutionService.Person(h, names), draft.LockUntil!.Value, h == me) : null,
        };
    }

    private static FindingView Finding(Finding finding) => new(finding.Code, finding.Severity.ToString().ToLowerInvariant(), RuleCatalogue.Render(finding))
    {
        NodeId = finding.NodeId,
        Pointer = finding.Pointer,
        Fix = RuleCatalogue.Text(finding.Code)?.Fix,
        RelatedNodeId = finding.RelatedNodeId,
        Arguments = finding.Arguments,
    };

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>What a save gave: the saved draft, or the error, with the current draft for a conflict.</summary>
public sealed record SaveOutcome
{
    /// <summary>A save that was accepted.</summary>
    public SaveOutcome(DraftSavedView saved) => Saved = saved;

    /// <summary>A save that was refused.</summary>
    public SaveOutcome(Error error) => Error = error;

    /// <summary>The save, when accepted.</summary>
    public DraftSavedView? Saved { get; }

    /// <summary>Why it was refused.</summary>
    public Error? Error { get; }

    /// <summary>The draft as <c>GET</c> answers it, for a conflict.</summary>
    public DraftView? Current { get; init; }

    /// <summary>The designs an upgrade created.</summary>
    public IReadOnlyList<string> Created { get; init; } = [];
}

/// <summary>The designs a document names in its fields that accept one, for pass 5's cycles.</summary>
internal static class DesignReferences
{
    public static IReadOnlyList<string> Of(JsonNode document, NodeCatalogue catalogue)
    {
        if (CanvasReader.Read(document) is not { IsReadable: true } reading)
        {
            return [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var tree = new Canvas.References.DocumentTree(reading.Document, catalogue);
        foreach (var located in tree.All)
        {
            if (tree.DescriptorOf(located.Node) is not { } descriptor || located.Node.Config.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var field in SchemaAnnotations.Read(descriptor.ConfigSchema).Where(f => f.Accepts?.Kind == "design" && !f.Pointer.Contains('*', StringComparison.Ordinal)))
            {
                var name = field.Pointer.TrimStart('/');
                if (located.Node.Config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } slug)
                {
                    names.Add(slug);
                }
            }
        }

        return [.. names];
    }
}
