using System.Globalization;
using System.Text.Json;
using Npgsql;
using Prism.Studio.Design;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Publication;

/// <summary>A request to activate a version of a context layer (L04, section 10).</summary>
public sealed record ActivateBody
{
    /// <summary>The version whose templates become current.</summary>
    public int? Version { get; init; }

    /// <summary><c>new-documents</c> (the default): only documents that arrive from now on take the templates; <c>all-documents</c>: every
    /// document is ingested again.</summary>
    public string? Reapply { get; init; }

    /// <summary>For <c>all-documents</c>: true to go ahead; without it the answer is the preview of what would be ingested again.</summary>
    public bool Confirm { get; init; }
}

/// <summary>One dataset of an activation or its preview.</summary>
/// <param name="Dataset">The dataset's identifier in Prism-RAG.</param>
/// <param name="Documents">The documents it holds; in a preview, those re-ingesting every document would ingest again.</param>
/// <param name="Affected">The documents whose configuration the pins changed.</param>
/// <param name="Reingesting">The ingestion runs Prism-RAG started, followed through the forwarded routes of the dataset.</param>
public sealed record DatasetActivationView(string Dataset, long Documents, long Affected, int Reingesting);

/// <summary>An activation's answer: what it did, or, unconfirmed, what it would re-ingest.</summary>
/// <param name="Version">The version.</param>
/// <param name="Reapply"><c>new-documents</c> or <c>all-documents</c>.</param>
/// <param name="Activated">False for a preview, which changed nothing.</param>
/// <param name="Datasets">Each dataset the layer pins.</param>
public sealed record ActivationView(int Version, string Reapply, bool Activated, IReadOnlyList<DatasetActivationView> Datasets)
{
    /// <summary>The version that was live before; null for a layer's first activation.</summary>
    public int? Previous { get; init; }
}

/// <summary>Activation of a context layer (T10.4; L04, section 10): a version's templates made current in a second, deliberate step that says what it
/// will re-ingest. Reads the version's pins; for <c>all-documents</c> without <c>confirm</c>, answers how many documents each dataset would ingest again
/// and changes nothing; pins the templates in Prism-RAG (<see cref="IContextPlane.ActivateAsync"/>); then moves <c>live_version</c> with an audit
/// record. Prism-RAG first, so that a repeat after a failure between the two finds the datasets pinned and completes.</summary>
public sealed class ContextActivation(IDesignDrafts drafts, ContextPassSeven context, StudioDataSource source, IWorkspaceContext workspace, TimeProvider time)
{
    /// <summary>The audit action of an activation.</summary>
    public const string ActivatedAction = "studio.context.activated";

    /// <summary>A hook a test uses to fail an activation between Prism-RAG and Studio's own change.</summary>
    internal Func<ValueTask>? Fault { get; set; }

    /// <summary>Activates, or previews.</summary>
    public async Task<Result<ActivationView>> ActivateAsync(string solution, string design, ActivateBody? body, CancellationToken ct)
    {
        if (!context.Installed)
        {
            return StudioErrors.Create(StudioErrors.ContextNotInstalled, "A context layer is activated in Prism-RAG, which this deployment does not have.");
        }

        if (body?.Version is not { } number || number < 1)
        {
            return Field("version", "An activation names the version to make current.");
        }

        var reapply = body.Reapply ?? "new-documents";
        if (reapply is not ("new-documents" or "all-documents"))
        {
            return Field("reapply", "Re-apply is new-documents or all-documents.");
        }

        var found = await drafts.FindAsync(solution, design, Permission.Publish, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var handle = found.Value!;
        if (handle.Kind != "context")
        {
            return Field("design", "Only a context layer is activated; an app makes another design's version live.");
        }

        var principal = workspace.RequirePrincipal();
        ContextArtefacts? layer;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var read = tx.Command("SELECT artefacts FROM prism_studio.design_versions WHERE design_id = @design AND number = @number");
            read.Parameters.AddWithValue("design", handle.Id);
            read.Parameters.AddWithValue("number", number);
            layer = await read.ExecuteScalarAsync(ct) is string stored ? ContextArtefacts.Read(stored) : null;
        }

        if (layer is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The context layer has no version {number}.");
        }

        var pins = layer.DatasetPins;
        try
        {
            if (reapply == "all-documents" && !body.Confirm)
            {
                var preview = await context.Plane.PreviewActivationAsync(principal, layer.Binding, pins, ct);
                return new ActivationView(number, reapply, Activated: false, [.. preview.Select(View)]);
            }

            var activated = await context.Plane.ActivateAsync(principal, layer.Binding, pins, reapply == "all-documents" ? ReapplyMode.AllDocuments : ReapplyMode.NewDocuments, ct);
            if (Fault is { } fault)
            {
                await fault();
            }

            var previous = await LiveAsync(principal, handle, number, reapply, ct);
            return new ActivationView(number, reapply, Activated: true, [.. activated.Select(View)]) { Previous = previous };
        }
        catch (PlaneException exception)
        {
            return exception.Error;
        }
    }

    private static DatasetActivationView View(DatasetActivation activation) => new(activation.Dataset, activation.Documents, activation.Affected, activation.Reingesting);

    // live_version and the audit record, in one transaction.
    private async Task<int?> LiveAsync(Principal principal, DesignHandle handle, int number, string reapply, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        int? previous;
        await using (var read = tx.Command("SELECT live_version FROM prism_studio.designs WHERE id = @id AND deleted_at IS NULL FOR UPDATE"))
        {
            read.Parameters.AddWithValue("id", handle.Id);
            previous = await read.ExecuteScalarAsync(ct) is int live ? live : null;
        }

        await using (var move = tx.Command("UPDATE prism_studio.designs SET live_version = @number, updated_at = @at WHERE id = @id"))
        {
            move.Parameters.AddWithValue("id", handle.Id);
            move.Parameters.AddWithValue("number", number);
            move.Parameters.AddWithValue("at", now);
            await move.ExecuteNonQueryAsync(ct);
        }

        var (kind, actor) = AuditActors.Of(principal);
        var details = new Dictionary<string, string>
        {
            ["number"] = number.ToString(CultureInfo.InvariantCulture),
            ["reapply"] = reapply,
        };
        if (previous is { } was)
        {
            details["previous"] = was.ToString(CultureInfo.InvariantCulture);
        }

        var entry = new AuditEntry(kind, actor, ActivatedAction, "design", handle.Id.ToString("D"), "success", now) { Details = details };
        await using (var insert = tx.Command("INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at) VALUES (@w, @entry, @at)"))
        {
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.Add(new NpgsqlParameter("entry", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(entry, OutboxAuditor.Json) });
            insert.Parameters.AddWithValue("at", now);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return previous;
    }

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}
