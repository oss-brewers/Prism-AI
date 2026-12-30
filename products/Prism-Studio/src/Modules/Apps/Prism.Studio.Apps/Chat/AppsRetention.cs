using System.Text.Json;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Chat;

/// <summary>The Apps module's part of the retention (T11.6): run links that have ended, older than the workspace keeps runs, with the files of
/// those runs (<c>run_blobs</c>); messages older than it
/// keeps transcripts, with their sessions' counts; uploads older than it keeps them, with the blobs no one else counts; and webhook calls. Sessions
/// themselves are <see cref="SessionRetention"/>'s.</summary>
public sealed class AppsRetention(StudioDataSource source, PostgreSqlAttachmentStore attachments) : IRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "apps";

    /// <inheritdoc />
    public async ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var removed = 0;
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            if (settings.RunsDays is { } runs)
            {
                removed += await DeleteAsync(tx, workspace, "DELETE FROM prism_studio.run_links WHERE workspace_id = @w AND final_status IS NOT NULL AND started_at < @before",
                    now.AddDays(-runs), ct);

                // The files of runs (run_blobs: large values of a flow's state, generated documents) go with the runs: those older than the
                // workspace keeps runs, but the files of a run that has not ended, or that a run that has not ended started, since a run that
                // waits for a person reads its state again when it goes on.
                removed += await DeleteAsync(tx, workspace, """
                    DELETE FROM prism_studio.run_blobs b
                     WHERE b.workspace_id = @w AND b.created_at < @before
                       AND NOT EXISTS (SELECT 1 FROM prism_studio.run_links l WHERE l.workspace_id = @w AND l.run_id = b.run_id AND l.final_status IS NULL)
                       AND NOT EXISTS (SELECT 1 FROM prism_studio.run_children c JOIN prism_studio.run_links l ON l.workspace_id = @w AND l.run_id = c.run_id
                                        WHERE c.workspace_id = @w AND c.child_run_id = b.run_id AND l.final_status IS NULL)
                    """, now.AddDays(-runs), ct);
                removed += await DeleteAsync(tx, workspace, "DELETE FROM prism_studio.run_children WHERE workspace_id = @w AND created_at < @before", now.AddDays(-runs), ct);
                removed += await DeleteAsync(tx, workspace, "DELETE FROM prism_studio.run_passages WHERE workspace_id = @w AND created_at < @before", now.AddDays(-runs), ct);
            }

            if (settings.TranscriptsDays is { } transcripts)
            {
                var sessions = new List<Guid>();
                await using (var delete = tx.Command("DELETE FROM prism_studio.messages WHERE workspace_id = @w AND created_at < @before RETURNING session_id"))
                {
                    delete.Parameters.AddWithValue("w", workspace.Value);
                    delete.Parameters.AddWithValue("before", now.AddDays(-transcripts));
                    await using var reader = await delete.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        sessions.Add(reader.GetGuid(0));
                        removed++;
                    }
                }

                if (sessions.Count > 0)
                {
                    await using var count = tx.Command("""
                        UPDATE prism_studio.sessions s SET message_count = (SELECT count(*) FROM prism_studio.messages m WHERE m.workspace_id = s.workspace_id AND m.session_id = s.id)
                        WHERE s.workspace_id = @w AND s.id = ANY(@sessions)
                        """);
                    count.Parameters.AddWithValue("w", workspace.Value);
                    count.Parameters.AddWithValue("sessions", sessions.Distinct().ToArray());
                    await count.ExecuteNonQueryAsync(ct);
                }
            }

            if (settings.WebhookCallsDays is { } calls)
            {
                removed += await DeleteAsync(tx, workspace, "DELETE FROM prism_studio.webhook_calls WHERE workspace_id = @w AND received_at < @before", now.AddDays(-calls), ct);
            }

            await tx.CommitAsync(ct);
        }

        if (settings.UploadsDays is { } uploads)
        {
            removed += await attachments.DeleteOlderAsync(workspace, now.AddDays(-uploads), ct);
        }

        return removed;
    }

    private static async Task<int> DeleteAsync(StudioTransaction tx, WorkspaceId workspace, string sql, DateTimeOffset before, CancellationToken ct)
    {
        await using var delete = tx.Command(sql);
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("before", before);
        return await delete.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>The Apps module's part of a person's request (T11.6): their sessions with their transcripts, attachments and the component's sessions,
/// deleted as a person's deletion of a session is; their uploads; the instances of Prism AI Workflow they started, erased through the run plane;
/// and the links of the runs they started. A subject is <c>user:&lt;id&gt;</c> or a visitor's identifier.</summary>
public sealed class AppsPrivacy(StudioDataSource source, ISessionStore sessions, ChatService chat, PostgreSqlAttachmentStore attachments, IRunPlane? runs = null)
    : IPrivacyParticipant
{
    /// <inheritdoc />
    public string Name => "apps";

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var (user, visitor) = Party(subject);
        var rows = new List<object>();
        await using var tx = await source.BeginForAsync(by.Workspace, ct);
        await using (var read = tx.Command("""
            SELECT s.id, s.title, s.created_at, m.role, m.text, m.created_at FROM prism_studio.sessions s
            LEFT JOIN prism_studio.messages m ON m.workspace_id = s.workspace_id AND m.session_id = s.id
            WHERE s.workspace_id = @w AND (s.user_id = @u OR s.visitor_id = @v) ORDER BY s.created_at, m.created_at
            """))
        {
            Bind(read, by.Workspace, user, visitor);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new
                {
                    session = reader.GetGuid(0),
                    title = reader.IsDBNull(1) ? null : reader.GetString(1),
                    sessionCreatedAt = reader.GetFieldValue<DateTimeOffset>(2),
                    role = reader.IsDBNull(3) ? null : reader.GetString(3),
                    text = reader.IsDBNull(4) ? null : reader.GetString(4),
                    at = reader.IsDBNull(5) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(5),
                });
            }
        }

        await using (var files = tx.Command("SELECT name, media_type, size_bytes, created_at FROM prism_studio.attachments WHERE workspace_id = @w AND (user_id = @u OR visitor_id = @v)"))
        {
            Bind(files, by.Workspace, user, visitor);
            await using var reader = await files.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new { file = reader.GetString(0), mediaType = reader.GetString(1), sizeBytes = reader.GetInt64(2), at = reader.GetFieldValue<DateTimeOffset>(3) });
            }
        }

        await using (var links = tx.Command("SELECT run_id, component, mode, trigger, started_at FROM prism_studio.run_links WHERE workspace_id = @w AND started_by = @s"))
        {
            links.Parameters.AddWithValue("w", by.Workspace.Value);
            links.Parameters.AddWithValue("s", subject);
            await using var reader = await links.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new { run = reader.GetString(0), component = reader.GetString(1), mode = reader.GetString(2), trigger = reader.GetString(3), at = reader.GetFieldValue<DateTimeOffset>(4) });
            }
        }

        return new PrivacyPart(Name, rows.Count) { Exported = JsonSerializer.SerializeToElement(rows) };
    }

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var (user, visitor) = Party(subject);
        var removed = 0;

        // The sessions, each as a person's deletion of a session is: transcript, attachments and the component's session.
        var held = new List<Guid>();
        await using (var tx = await source.BeginForAsync(by.Workspace, ct))
        {
            await using var read = tx.Command("SELECT id FROM prism_studio.sessions WHERE workspace_id = @w AND (user_id = @u OR visitor_id = @v)");
            Bind(read, by.Workspace, user, visitor);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                held.Add(reader.GetGuid(0));
            }
        }

        foreach (var id in held)
        {
            if (await sessions.GetAsync(by.Workspace, id, ct) is { } session && (await chat.DeleteSessionAsync(session, ct)).IsSuccess)
            {
                removed++;
            }
        }

        removed += await attachments.DeleteForPartyAsync(by.Workspace, user, visitor, ct);

        // The instances of flows the subject started, then the links of every run they started.
        var instances = new List<string>();
        await using (var tx = await source.BeginForAsync(by.Workspace, ct))
        {
            await using var read = tx.Command("SELECT component_ref FROM prism_studio.run_links WHERE workspace_id = @w AND started_by = @s AND component = 'workflow'");
            read.Parameters.AddWithValue("w", by.Workspace.Value);
            read.Parameters.AddWithValue("s", subject);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                instances.Add(reader.GetString(0));
            }
        }

        if (runs is { IsAvailable: true })
        {
            foreach (var instance in instances.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    await runs.EraseInstanceAsync(by, instance, ct);
                    removed++;
                }
                catch (PlaneException exception) when (exception.Error.Kind == ErrorKind.NotFound)
                {
                    // Erased already, by an earlier attempt of this request.
                }
            }
        }

        await using (var tx = await source.BeginForAsync(by.Workspace, ct))
        {
            // The files of those runs, and of the runs they started, before the links that name them go.
            await using (var files = tx.Command("""
                DELETE FROM prism_studio.run_blobs b
                 WHERE b.workspace_id = @w
                   AND (EXISTS (SELECT 1 FROM prism_studio.run_links l WHERE l.workspace_id = @w AND l.started_by = @s AND l.run_id = b.run_id)
                     OR EXISTS (SELECT 1 FROM prism_studio.run_children c JOIN prism_studio.run_links l ON l.workspace_id = @w AND l.run_id = c.run_id
                                 WHERE c.workspace_id = @w AND c.child_run_id = b.run_id AND l.started_by = @s))
                """))
            {
                files.Parameters.AddWithValue("w", by.Workspace.Value);
                files.Parameters.AddWithValue("s", subject);
                removed += await files.ExecuteNonQueryAsync(ct);
            }

            await using var delete = tx.Command("DELETE FROM prism_studio.run_links WHERE workspace_id = @w AND started_by = @s");
            delete.Parameters.AddWithValue("w", by.Workspace.Value);
            delete.Parameters.AddWithValue("s", subject);
            removed += await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return new PrivacyPart(Name, removed);
    }

    // A subject as a session's party: a person by their identifier, or a visitor.
    private static (Guid? User, string? Visitor) Party(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return Guid.TryParse(subject.StartsWith("user:", StringComparison.Ordinal) ? subject[5..] : subject, out var user) ? (user, null) : (null, subject);
    }

    private static void Bind(Npgsql.NpgsqlCommand command, WorkspaceId workspace, Guid? user, string? visitor)
    {
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("u", (object?)user ?? DBNull.Value);
        command.Parameters.AddWithValue("v", (object?)visitor ?? DBNull.Value);
    }
}

/// <summary>The runs a person started, from the run links (T11.6): what a component's part of a person's export reads the component's records by.</summary>
public sealed class SubjectRuns(StudioDataSource source) : ISubjectRuns
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SubjectRun>> ListAsync(WorkspaceId workspace, string subject, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT run_id, component, started_at FROM prism_studio.run_links WHERE workspace_id = @w AND started_by = @s ORDER BY started_at DESC, run_id DESC LIMIT @limit
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("s", subject);
        read.Parameters.AddWithValue("limit", limit);
        var runs = new List<SubjectRun>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            runs.Add(new SubjectRun(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }

        return runs;
    }
}
