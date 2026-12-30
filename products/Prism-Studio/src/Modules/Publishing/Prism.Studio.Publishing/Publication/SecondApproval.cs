using System.Text.Json;
using Npgsql;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Publishing.Publication;

/// <summary>A second person for a publication (T6.6): where the workspace's publishing rules ask for one, a publication that passes steps 1 to 6 is
/// stored as a pending change, listed in the inbox under <c>st:</c>, and applied by the decision of an approver who is not the publisher; a
/// rejection publishes nothing. Approvers are those the policy names (subjects or groups), or every member who may publish. A publication that
/// names apps to set live (<c>setLive</c>) records them, checked as the publisher, and its approval publishes and sets them live in one transaction,
/// each app's history naming the publisher as who asked and the approver as who approved.</summary>
public sealed class SecondApproval(Publisher publisher, StudioDataSource source, IWorkspaceContext context, IPolicyReader policies, TimeProvider time) : IPendingChanges
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Whether the workspace's publishing rules ask for a second person.</summary>
    public async Task<bool> RequiredAsync(CancellationToken ct) => (await policies.GetEffectiveAsync(ct)).Publishing.SecondApprover;

    /// <summary>Stores a publication as a pending change, once it passes the publication's own checks.</summary>
    public async Task<Result<PendingChange>> RequestAsync(string solution, string design, PublishBody? body, CancellationToken ct)
    {
        var check = await publisher.CheckAsync(solution, design, body, ct);
        if (!check.IsSuccess)
        {
            return check.Error!;
        }

        // What was asked, as the inbox shows it: the apps to set live, by slug, when the publication names any.
        var principal = context.RequirePrincipal();
        var asked = new System.Text.Json.Nodes.JsonObject { ["draftHash"] = body!.DraftHash, ["notes"] = body.Notes };
        if (check.Value!.Count > 0)
        {
            asked["setLive"] = new System.Text.Json.Nodes.JsonArray([.. check.Value.Select(app => (System.Text.Json.Nodes.JsonNode?)app)]);
        }

        var change = new PendingChange(Guid.CreateVersion7(time.GetUtcNow()), "publication", solution, design, principal.Subject, time.GetUtcNow())
        {
            Request = JsonSerializer.SerializeToElement(asked, Web),
        };
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.pending_changes (id, workspace_id, kind, solution, design, request, requested_by, requested_at)
            VALUES (@id, @w, @kind, @solution, @design, @request, @by, @at)
            """);
        insert.Parameters.AddWithValue("id", change.Id);
        insert.Parameters.AddWithValue("w", principal.Workspace.Value);
        insert.Parameters.AddWithValue("kind", change.Kind);
        insert.Parameters.AddWithValue("solution", solution);
        insert.Parameters.AddWithValue("design", design);
        insert.Parameters.Add(new NpgsqlParameter("request", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = change.Request.Value.GetRawText() });
        insert.Parameters.AddWithValue("by", change.RequestedBy);
        insert.Parameters.AddWithValue("at", change.RequestedAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return await WithRightsAsync(change, ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> HoldsAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        await using var read = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.pending_changes WHERE id = @id)");
        read.Parameters.AddWithValue("id", id);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PendingChange>> ListAsync(CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var changes = new List<PendingChange>();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var read = tx.Command("""
                SELECT id, kind, solution, design, request, requested_by, requested_at FROM prism_studio.pending_changes
                 WHERE workspace_id = prism_studio.current_workspace() AND decision IS NULL ORDER BY requested_at
                """);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                changes.Add(Row(reader));
            }
        }

        var listed = new List<PendingChange>();
        foreach (var change in changes)
        {
            listed.Add(await WithRightsAsync(change, ct));
        }

        return listed;
    }

    /// <inheritdoc />
    public async ValueTask<Result<PendingChange>> DecideAsync(Guid id, bool approve, string? comment, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        PendingChange? change;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using (var read = tx.Command("""
                SELECT id, kind, solution, design, request, requested_by, requested_at FROM prism_studio.pending_changes
                 WHERE id = @id AND decision IS NULL FOR UPDATE
                """))
            {
                read.Parameters.AddWithValue("id", id);
                await using var reader = await read.ExecuteReaderAsync(ct);
                change = await reader.ReadAsync(ct) ? Row(reader) : null;
            }

            if (change is null)
            {
                return StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The change was decided already, or there is no such change.");
            }

            change = await WithRightsAsync(change, ct);
            if (change.RequestedBy == principal.Subject)
            {
                return StudioErrors.Create(StudioErrors.AuthForbidden, "The publisher may not approve their own publication.");
            }

            if (!change.CanDecide)
            {
                return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an approver of the workspace's publishing rules decides a publication.");
            }

            await using var decide = tx.Command("""
                UPDATE prism_studio.pending_changes SET decision = @decision, decided_by = @by, decided_at = @at, comment = @comment WHERE id = @id
                """);
            decide.Parameters.AddWithValue("id", id);
            decide.Parameters.AddWithValue("decision", approve ? "approved" : "rejected");
            decide.Parameters.AddWithValue("by", principal.Subject);
            decide.Parameters.AddWithValue("at", time.GetUtcNow());
            decide.Parameters.AddWithValue("comment", (object?)comment ?? DBNull.Value);
            await decide.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (!approve)
        {
            return change with { CanDecide = false };
        }

        // Applied by the approver: the publication's own checks run again, against the draft as it is now. The apps the publisher asked to set
        // live go live in the publication's transaction, for the publisher and approved by this person.
        var request = change.Request!.Value;
        IReadOnlyList<string>? setLive = request.TryGetProperty("setLive", out var apps) && apps.ValueKind == JsonValueKind.Array
            ? [.. apps.EnumerateArray().Where(app => app.ValueKind == JsonValueKind.String).Select(app => app.GetString()!)]
            : null;
        var published = await publisher.PublishAsync(change.Solution, change.Design, new PublishBody
        {
            DraftHash = request.GetProperty("draftHash").GetString(),
            Notes = request.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.String ? notes.GetString() : null,
            SetLive = setLive,
        }, null, ct, setLive is { Count: > 0 } ? new PublicationLiveRequester(change.RequestedBy) : null);
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var outcome = tx.Command("UPDATE prism_studio.pending_changes SET outcome = @outcome WHERE id = @id");
            outcome.Parameters.AddWithValue("id", id);
            outcome.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlTypes.NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(published.IsSuccess
                    ? (object)new { version = published.Value!.Version.Number, unchanged = published.Value.Unchanged, live = published.Value.Live?.Select(l => l.App) }
                    : new { error = published.Error!.Code }, Web),
            });
            await outcome.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return published.IsSuccess ? change with { CanDecide = false } : published.Error!;
    }

    private static PendingChange Row(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6))
        {
            Request = JsonElement.Parse(reader.GetString(4)),
        };

    private async Task<PendingChange> WithRightsAsync(PendingChange change, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var approvers = (await policies.GetEffectiveAsync(ct)).Publishing.Approvers;
        var may = change.RequestedBy != principal.Subject
            && (approvers.Count == 0 ? context.Holds(Permission.Publish) : approvers.Contains(principal.Subject) || principal.Groups.Any(approvers.Contains));
        return change with { Approvers = approvers, CanDecide = may };
    }
}
