using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>A page of a list: its items, and the cursor of the next page, null on the last (L09, section 1).</summary>
/// <typeparam name="T">What is listed.</typeparam>
/// <param name="Items">The items.</param>
/// <param name="NextCursor">The cursor of the next page.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>How deleting a session went.</summary>
public enum SessionDeletion
{
    /// <summary>It was deleted, with its transcript and attachments.</summary>
    Deleted,

    /// <summary>The workspace has no such session.</summary>
    NotFound,

    /// <summary>A run holds it: it was left as it was.</summary>
    Busy,
}

/// <summary>What the chat app keeps of a conversation beyond a turn (T9.1; L07, sections 2 and 3): its sessions listed, renamed, pinned and
/// deleted; the transcript a page at a time; feedback on an answer; the title made after the first turn; the follow-up questions after an answer;
/// and what retention removes.</summary>
public interface IConversationStore
{
    /// <summary>A party's sessions of an app: pinned first, then the most recently active, a page at a time.</summary>
    ValueTask<Page<Session>> ListAsync(WorkspaceId workspace, Guid app, SessionParty party, string? cursor, int limit, CancellationToken ct);

    /// <summary>Sets a session's title as its user's; false when there is no such session.</summary>
    ValueTask<bool> RenameAsync(WorkspaceId workspace, Guid session, string title, CancellationToken ct);

    /// <summary>Sets a title made after the first turn, only when the session has none: false when it had one, or its user named it.</summary>
    ValueTask<bool> SetTitleOnceAsync(WorkspaceId workspace, Guid session, string title, CancellationToken ct);

    /// <summary>Pins or unpins a session; false when there is no such session.</summary>
    ValueTask<bool> PinAsync(WorkspaceId workspace, Guid session, bool pinned, CancellationToken ct);

    /// <summary>A page of a session's transcript, oldest first.</summary>
    ValueTask<Page<Message>> ReadPageAsync(WorkspaceId workspace, Guid session, string? cursor, int limit, CancellationToken ct);

    /// <summary>Rates an answer, or takes the rating back with a null rating; false when the session has no answer of that identifier.</summary>
    ValueTask<bool> SetFeedbackAsync(WorkspaceId workspace, Guid session, Guid message, int? rating, string? comment, CancellationToken ct);

    /// <summary>Records the follow-up questions suggested after an answer.</summary>
    ValueTask SetSuggestionsAsync(WorkspaceId workspace, Guid session, Guid message, IReadOnlyList<string> suggestions, CancellationToken ct);

    /// <summary>Deletes a session that no run holds, with its transcript, its attachments and the blobs no one else counts; the session as it was
    /// is returned for its component session.</summary>
    ValueTask<(SessionDeletion Outcome, Session? Session)> DeleteAsync(WorkspaceId workspace, Guid session, CancellationToken ct);

    /// <summary>The sessions no run holds that were last active before a time, oldest first.</summary>
    ValueTask<IReadOnlyList<Session>> ListInactiveAsync(WorkspaceId workspace, DateTimeOffset before, int limit, CancellationToken ct);

    /// <summary>How long the workspace keeps sessions; null to keep them until they are deleted.</summary>
    ValueTask<TimeSpan?> SessionRetentionAsync(WorkspaceId workspace, CancellationToken ct);

    /// <summary>Sets how long the workspace keeps sessions, runs and transcripts, in days (the routes of T11.6 call it).</summary>
    ValueTask SetRetentionAsync(WorkspaceId workspace, int? sessionsDays, int? runsDays, int? transcriptsDays, DateTimeOffset at, CancellationToken ct);
}

/// <summary>The conversations on Studio's schema.</summary>
public sealed class PostgreSqlConversationStore(StudioDataSource source) : IConversationStore
{
    /// <summary>The longest title.</summary>
    public const int MaximumTitleLength = 256;

    private const string SessionColumns = "id, app_id, user_id, visitor_id, title, component_session, busy_run, message_count, created_at, last_activity_at, pinned, title_by_user";

    /// <inheritdoc />
    public async ValueTask<Page<Session>> ListAsync(WorkspaceId workspace, Guid app, SessionParty party, string? cursor, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(party);
        limit = Math.Clamp(limit, 1, 200);
        var after = DecodeSessionCursor(cursor);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"""
            SELECT {SessionColumns} FROM prism_studio.sessions
             WHERE workspace_id = @w AND app_id = @app AND {(party is SessionParty.User ? "user_id = @party" : "visitor_id = @party")}
               {(after is null ? string.Empty : "AND (pinned, last_activity_at, id) < (@p, @t, @id)")}
             ORDER BY pinned DESC, last_activity_at DESC, id DESC LIMIT @limit
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("app", app);
        command.Parameters.AddWithValue("party", party is SessionParty.User user ? user.Id : ((SessionParty.Visitor)party).Id);
        command.Parameters.AddWithValue("limit", limit + 1);
        if (after is { } a)
        {
            command.Parameters.AddWithValue("p", a.Pinned);
            command.Parameters.AddWithValue("t", a.At);
            command.Parameters.AddWithValue("id", a.Id);
        }

        var items = new List<Session>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(ReadSession(reader, workspace));
        }

        if (items.Count <= limit)
        {
            return new Page<Session>(items, null);
        }

        items.RemoveAt(limit);
        var last = items[^1];
        return new Page<Session>(items, Encode($"{(last.Pinned ? 1 : 0)}|{last.LastActivityAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{last.Id}"));
    }

    /// <inheritdoc />
    public ValueTask<bool> RenameAsync(WorkspaceId workspace, Guid session, string title, CancellationToken ct) =>
        UpdateAsync(workspace, session, "title = @title, title_by_user = true", c => c.Parameters.AddWithValue("title", Title(title)), ct);

    /// <inheritdoc />
    public ValueTask<bool> SetTitleOnceAsync(WorkspaceId workspace, Guid session, string title, CancellationToken ct) =>
        UpdateAsync(workspace, session, "title = @title", c => c.Parameters.AddWithValue("title", Title(title)), ct, "title IS NULL AND NOT title_by_user");

    /// <inheritdoc />
    public ValueTask<bool> PinAsync(WorkspaceId workspace, Guid session, bool pinned, CancellationToken ct) =>
        UpdateAsync(workspace, session, "pinned = @pinned", c => c.Parameters.AddWithValue("pinned", pinned), ct);

    private static string Title(string title)
    {
        var trimmed = title.Trim();
        return trimmed.Length > MaximumTitleLength ? trimmed[..MaximumTitleLength] : trimmed;
    }

    private async ValueTask<bool> UpdateAsync(WorkspaceId workspace, Guid session, string set, Action<NpgsqlCommand> bind, CancellationToken ct, string? when = null)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"UPDATE prism_studio.sessions SET {set} WHERE workspace_id = @w AND id = @id{(when is null ? string.Empty : " AND " + when)}");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", session);
        bind(command);
        var changed = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return changed;
    }

    /// <inheritdoc />
    public async ValueTask<Page<Message>> ReadPageAsync(WorkspaceId workspace, Guid session, string? cursor, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        var after = cursor is null ? 0 : int.TryParse(Decode(cursor), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) ? ordinal : 0;
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"""
            SELECT {PostgreSqlSessionStore.MessageColumns} FROM prism_studio.messages
             WHERE workspace_id = @w AND session_id = @s AND ordinal > @after ORDER BY ordinal LIMIT @limit
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", session);
        command.Parameters.AddWithValue("after", after);
        command.Parameters.AddWithValue("limit", limit + 1);
        var items = new List<Message>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(PostgreSqlSessionStore.ReadMessage(reader, session));
        }

        if (items.Count <= limit)
        {
            return new Page<Message>(items, null);
        }

        items.RemoveAt(limit);
        return new Page<Message>(items, Encode(items[^1].Ordinal.ToString(CultureInfo.InvariantCulture)));
    }

    /// <inheritdoc />
    public async ValueTask<bool> SetFeedbackAsync(WorkspaceId workspace, Guid session, Guid message, int? rating, string? comment, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.messages SET feedback = @rating, feedback_comment = @comment
             WHERE workspace_id = @w AND session_id = @s AND id = @id AND role = 'assistant'
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", session);
        command.Parameters.AddWithValue("id", message);
        command.Parameters.Add(new NpgsqlParameter("rating", NpgsqlDbType.Smallint) { Value = rating is { } r ? (short)r : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("comment", NpgsqlDbType.Text) { Value = rating is null || string.IsNullOrWhiteSpace(comment) ? DBNull.Value : comment.Trim() });
        var changed = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return changed;
    }

    /// <inheritdoc />
    public async ValueTask SetSuggestionsAsync(WorkspaceId workspace, Guid session, Guid message, IReadOnlyList<string> suggestions, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("UPDATE prism_studio.messages SET suggestions = @suggestions WHERE workspace_id = @w AND session_id = @s AND id = @id");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", session);
        command.Parameters.AddWithValue("id", message);
        command.Parameters.Add(new NpgsqlParameter("suggestions", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(suggestions) });
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<(SessionDeletion Outcome, Session? Session)> DeleteAsync(WorkspaceId workspace, Guid session, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        Session found;
        await using (var read = tx.Command($"SELECT {SessionColumns} FROM prism_studio.sessions WHERE workspace_id = @w AND id = @id FOR UPDATE"))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            read.Parameters.AddWithValue("id", session);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return (SessionDeletion.NotFound, null);
            }

            found = ReadSession(reader, workspace);
        }

        if (found.BusyRun is not null)
        {
            return (SessionDeletion.Busy, found);
        }

        await PostgreSqlAttachmentStore.DeleteForSessionsAsync(tx, workspace, [session], ct);
        foreach (var sql in new[]
                 {
                     "DELETE FROM prism_studio.messages WHERE workspace_id = @w AND session_id = @id",
                     "DELETE FROM prism_studio.sessions WHERE workspace_id = @w AND id = @id",
                 })
        {
            await using var delete = tx.Command(sql);
            delete.Parameters.AddWithValue("w", workspace.Value);
            delete.Parameters.AddWithValue("id", session);
            await delete.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (SessionDeletion.Deleted, found);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Session>> ListInactiveAsync(WorkspaceId workspace, DateTimeOffset before, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"""
            SELECT {SessionColumns} FROM prism_studio.sessions
             WHERE workspace_id = @w AND last_activity_at < @before AND busy_run IS NULL ORDER BY last_activity_at LIMIT @limit
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("before", before);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 1000));
        var items = new List<Session>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(ReadSession(reader, workspace));
        }

        return items;
    }

    /// <inheritdoc />
    public async ValueTask<TimeSpan?> SessionRetentionAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT sessions_days FROM prism_studio.workspace_retention WHERE workspace_id = @w");
        command.Parameters.AddWithValue("w", workspace.Value);
        return await command.ExecuteScalarAsync(ct) is int days ? TimeSpan.FromDays(days) : null;
    }

    /// <inheritdoc />
    public async ValueTask SetRetentionAsync(WorkspaceId workspace, int? sessionsDays, int? runsDays, int? transcriptsDays, DateTimeOffset at, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.workspace_retention (workspace_id, runs_days, sessions_days, transcripts_days, updated_at) VALUES (@w, @runs, @sessions, @transcripts, @at)
            ON CONFLICT (workspace_id) DO UPDATE SET runs_days = EXCLUDED.runs_days, sessions_days = EXCLUDED.sessions_days,
                transcripts_days = EXCLUDED.transcripts_days, updated_at = EXCLUDED.updated_at
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.Add(new NpgsqlParameter("runs", NpgsqlDbType.Integer) { Value = (object?)runsDays ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("sessions", NpgsqlDbType.Integer) { Value = (object?)sessionsDays ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("transcripts", NpgsqlDbType.Integer) { Value = (object?)transcriptsDays ?? DBNull.Value });
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static Session ReadSession(NpgsqlDataReader reader, WorkspaceId workspace) =>
        new(reader.GetGuid(0), workspace, reader.GetGuid(1), reader.IsDBNull(2) ? new SessionParty.Visitor(reader.GetString(3)) : new SessionParty.User(reader.GetGuid(2)))
        {
            Title = reader.IsDBNull(4) ? null : reader.GetString(4),
            ComponentSession = reader.IsDBNull(5) ? null : reader.GetString(5),
            BusyRun = reader.IsDBNull(6) ? null : reader.GetString(6),
            MessageCount = reader.GetInt32(7),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(8),
            LastActivityAt = reader.GetFieldValue<DateTimeOffset>(9),
            Pinned = reader.GetBoolean(10),
            TitleByUser = reader.GetBoolean(11),
        };

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? Decode(string cursor)
    {
        try
        {
            var text = cursor.Replace('-', '+').Replace('_', '/');
            return Encoding.UTF8.GetString(Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=')));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static (bool Pinned, DateTimeOffset At, Guid Id)? DecodeSessionCursor(string? cursor)
    {
        if (cursor is null || Decode(cursor) is not { } text || text.Split('|') is not [var pinned, var ticks, var id]
            || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t) || !Guid.TryParse(id, out var guid))
        {
            return null;
        }

        return (pinned == "1", new DateTimeOffset(t, TimeSpan.Zero), guid);
    }
}
