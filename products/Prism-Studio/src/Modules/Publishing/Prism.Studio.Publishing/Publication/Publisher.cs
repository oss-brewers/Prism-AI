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
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Design;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Publishing.Resolution;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Publication;

/// <summary>A request to publish a design's draft (L09, section 2.3).</summary>
public sealed record PublishBody
{
    /// <summary>The hash of the draft the builder looked at.</summary>
    public string? DraftHash { get; init; }

    /// <summary>What the version brings, for the version panel.</summary>
    public string? Notes { get; init; }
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

/// <summary>What a version runs: an artefact by kind, name and version.</summary>
/// <param name="Kind"><c>agent</c> or <c>workflow</c>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">Its version.</param>
public sealed record EntryView(string Kind, string Name, string Version);

/// <summary>An artefact of a version, with its content's hash.</summary>
/// <param name="Kind"><c>agent</c> or <c>workflow</c>.</param>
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
    IReadOnlyList<WarningView> Warnings, IReadOnlyList<string> LiveIn);

/// <summary>Publishes a design's draft (T6.5; L04, section 7): authorise; read the draft and compare its hash; validate passes 1 to 6 at the publish
/// stage against the policy in force; resolve; compile; then one transaction that locks the design, checks the draft again, writes the version and
/// every artefact, moves <c>latest_version</c>, and writes the outbox event and the audit record. Nothing is written unless all of it is. A draft whose
/// hash and pins equal the latest version's is answered with that version, unchanged; a request repeated under its key is answered as it was.</summary>
public sealed class Publisher(IDesignDrafts drafts, ReferenceResolver resolver, INodeCatalogueProvider nodes, StudioDataSource source, IWorkspaceContext context,
    OutboxWriter outbox, IUserDirectory directory, TimeProvider time)
{
    /// <summary>The integration event a publication announces.</summary>
    public const string PublishedEvent = "studio.design.published";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly string StudioVersion = typeof(Publisher).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>Hooks a test uses to fail a publication at a step: before the transaction, inside it, and after it commits.</summary>
    internal Func<string, ValueTask>? Fault { get; set; }

    /// <summary>Publishes. A refusal carries its code: draft changed, invalid, unresolved, conflict, or the artefact collision of a defect.</summary>
    public async Task<Result<PublicationView>> PublishAsync(string solution, string design, PublishBody? body, string? idempotencyKey, CancellationToken ct)
    {
        if (body?.DraftHash is not { Length: > 0 } draftHash)
        {
            return Field("draftHash", "A publication names the hash of the draft it publishes.");
        }

        if (body.Notes is { Length: > 4000 })
        {
            return Field("notes", "Notes have at most 4,000 characters.");
        }

        // Step 1: the caller may publish this design.
        var found = await drafts.FindAsync(solution, design, Permission.Publish, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var handle = found.Value;
        var principal = context.RequirePrincipal();
        var request = RequestHash(handle.Id, body);
        if (idempotencyKey is { } key && await StoredAsync(principal.Workspace, handle.Id, key, request, ct) is { } stored)
        {
            return stored;
        }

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
            return StudioErrors.Create(StudioErrors.ContextNotInstalled, "A context layer is published to Prism-RAG, which this deployment does not have.");
        }

        // Steps 3 and 4: validation at the publish stage, against the policy in force.
        var validation = await drafts.ValidateAsync(handle, draft.Document, forTest: false, ct);
        if (validation.Findings.Any(f => f.Severity == FindingSeverity.Error))
        {
            return Invalid(validation.Findings);
        }

        // Step 5: everything the document names, as values.
        var resolved = await resolver.ResolveAsync(reading.Document, nodes.Catalogue, new ResolutionScope(ResolutionMode.Publish, solution), ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error!;
        }

        var (references, pins) = resolved.Value;
        var latest = await LatestAsync(principal.Workspace, handle.Id, ct);
        if (latest is { } same && same.DocumentHash == draft.Hash && same.PinsHash == pins.Hash())
        {
            return await ViewAsync(same, unchanged: true, validation.Findings, principal.Workspace, handle.Id, ct);
        }

        // Step 6: the plans.
        var number = (latest?.Number ?? 0) + 1;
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
            Mode = PublicationMode.Publish,
            VersionNumber = number,
        });
        if (compiled.HasErrors)
        {
            return Invalid(compiled.Findings);
        }

        await FaultAsync("before");

        // Step 8: the transaction.
        var now = time.GetUtcNow();
        var versionId = Guid.CreateVersion7(now);
        var artefacts = compiled.Artefacts.Select(a => new PublishedArtefact(principal.Workspace, a.Ref)
        {
            Schema = a.Schema,
            Content = a.Content.ToArray(),
            ContentHash = Canonical.Hash(JsonNode.Parse(a.Content.Span)),
            DesignVersion = new DesignVersionId(versionId),
        }).ToList();
        var version = new StoredVersion(versionId, number, draft.Hash, pins.Hash(), [.. artefacts.Select(View)], now, handle.Actor, body.Notes, pins.ToJson().ToJsonString());
        var view = await ViewAsync(version, unchanged: false, validation.Findings, principal.Workspace, handle.Id, ct);
        try
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);
            await using (var lockDesign = tx.Command("SELECT latest_version FROM prism_studio.designs WHERE id = @id AND deleted_at IS NULL FOR UPDATE"))
            {
                lockDesign.Parameters.AddWithValue("id", handle.Id);
                var current = await lockDesign.ExecuteScalarAsync(ct);
                if (current is null)
                {
                    return StudioErrors.Create(StudioErrors.NotFound, "There is no such solution or design.");
                }

                if ((current is DBNull ? 0 : (int)current) != number - 1)
                {
                    return StudioErrors.Create(StudioErrors.PublishConflict, "Another publication of this design came first; publish again.");
                }
            }

            await using (var check = tx.Command("SELECT revision FROM prism_studio.drafts WHERE design_id = @id"))
            {
                check.Parameters.AddWithValue("id", handle.Id);
                if (await check.ExecuteScalarAsync(ct) is not long revision || revision != draft.Revision)
                {
                    return DraftChanged(null);
                }
            }

            await using (var insert = tx.Command("""
                INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, notes, pins, artefacts, policy_version, studio_version,
                                                          published_by, published_at)
                VALUES (@id, @w, @design, @number, @document, @hash, @notes, @pins, @artefacts, @policy, @studio, @by, @at)
                """))
            {
                insert.Parameters.AddWithValue("id", versionId);
                insert.Parameters.AddWithValue("w", principal.Workspace.Value);
                insert.Parameters.AddWithValue("design", handle.Id);
                insert.Parameters.AddWithValue("number", number);
                insert.Parameters.Add(new NpgsqlParameter("document", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = draft.Document });
                insert.Parameters.AddWithValue("hash", draft.Hash);
                insert.Parameters.AddWithValue("notes", (object?)body.Notes ?? DBNull.Value);
                insert.Parameters.Add(new NpgsqlParameter("pins", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = version.Pins });
                insert.Parameters.Add(new NpgsqlParameter("artefacts", NpgsqlTypes.NpgsqlDbType.Jsonb)
                {
                    Value = JsonSerializer.Serialize(compiled.Artefacts.Select(a => a.Ref), PlanJson.Options),
                });
                insert.Parameters.AddWithValue("policy", validation.PolicyVersion);
                insert.Parameters.AddWithValue("studio", StudioVersion);
                insert.Parameters.AddWithValue("by", handle.Actor);
                insert.Parameters.AddWithValue("at", now);
                await insert.ExecuteNonQueryAsync(ct);
            }

            var writer = new PostgreSqlArtifactWriter(source, time);
            foreach (var artefact in artefacts)
            {
                await writer.AddAsync(tx, artefact, ct);
            }

            await using (var move = tx.Command("UPDATE prism_studio.designs SET latest_version = @number, updated_at = @at WHERE id = @id"))
            {
                move.Parameters.AddWithValue("id", handle.Id);
                move.Parameters.AddWithValue("number", number);
                move.Parameters.AddWithValue("at", now);
                await move.ExecuteNonQueryAsync(ct);
            }

            await FaultAsync("inside");
            await outbox.WriteAsync(tx, PublishedEvent, JsonSerializer.SerializeToElement(new
            {
                design = handle.Id,
                solution,
                slug = design,
                version = versionId,
                number,
                entry = view.Entry,
            }, Web), System.Diagnostics.Activity.Current?.Id, ct);
            await AuditAsync(tx, principal, handle, versionId, number, pins, validation.PolicyVersion, now, ct);
            if (idempotencyKey is { } remember)
            {
                await RememberAsync(tx, principal.Workspace, handle.Id, remember, request, view, now, ct);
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

        await FaultAsync("after");
        return view;
    }

    private static string RequestHash(Guid design, PublishBody body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{design:N}\n{body.DraftHash}\n{body.Notes}")));

    private static ArtefactView View(PublishedArtefact artefact) =>
        new(artefact.Ref.Kind == ArtefactKind.Workflow ? "workflow" : "agent", artefact.Ref.Name, artefact.Ref.Version, artefact.ContentHash);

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

        var refs = JsonSerializer.Deserialize<List<ArtefactRef>>(reader.GetString(4), PlanJson.Options) ?? [];
        var pinsJson = reader.GetString(3);
        var (versionId, number, hash) = (reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2));
        var (at, by, notes) = (reader.GetFieldValue<DateTimeOffset>(5), reader.GetGuid(6), reader.IsDBNull(7) ? null : reader.GetString(7));
        await reader.DisposeAsync();
        var hashes = await HashesAsync(tx, refs, ct);
        return new StoredVersion(versionId, number, hash, Pins.Read(pinsJson).Hash(),
            [.. refs.Select(r => new ArtefactView(r.Kind == ArtefactKind.Workflow ? "workflow" : "agent", r.Name, r.Version, hashes.GetValueOrDefault(r, string.Empty)))],
            at, by, notes, pinsJson);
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
        var entry = version.Artefacts[0];
        return new PublicationView(
            new VersionView(version.Id, version.Number, version.DocumentHash, version.PublishedAt, new PublisherView(version.PublishedBy.ToString("D"), name)) { Notes = version.Notes },
            unchanged,
            new EntryView(entry.Kind, entry.Name, entry.Version),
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
        DateTimeOffset at, CancellationToken ct)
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

    private sealed record StoredVersion(Guid Id, int Number, string DocumentHash, string PinsHash, IReadOnlyList<ArtefactView> Artefacts, DateTimeOffset PublishedAt,
        Guid PublishedBy, string? Notes, string Pins);
}
