using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The apps of a workspace.</summary>
public interface IAppStore
{
    /// <summary>Adds an app; false when the workspace has an app of that slug.</summary>
    ValueTask<bool> AddAsync(App app, CancellationToken ct);

    /// <summary>An app by its identifier; null when the workspace has none.</summary>
    ValueTask<App?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct);

    /// <summary>An app by its slug; null when the workspace has none.</summary>
    ValueTask<App?> FindBySlugAsync(WorkspaceId workspace, string slug, CancellationToken ct);

    /// <summary>Writes an app's state, access, settings and live version.</summary>
    ValueTask UpdateAsync(App app, CancellationToken ct);
}

/// <summary>The sessions of apps, and their transcripts.</summary>
public interface ISessionStore
{
    /// <summary>Adds a session.</summary>
    ValueTask AddAsync(Session session, CancellationToken ct);

    /// <summary>A session; null when the workspace has none.</summary>
    ValueTask<Session?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct);

    /// <summary>Takes a free session for a run: false when another run holds it.</summary>
    ValueTask<bool> TryTakeAsync(WorkspaceId workspace, Guid session, RunId run, CancellationToken ct);

    /// <summary>Releases a session the run holds; nothing when another run holds it.</summary>
    ValueTask ReleaseAsync(WorkspaceId workspace, Guid session, RunId run, CancellationToken ct);

    /// <summary>Records the session identifier given to Prism-Agents, once.</summary>
    ValueTask SetComponentSessionAsync(WorkspaceId workspace, Guid session, string componentSession, CancellationToken ct);

    /// <summary>Writes the session's conversation variables, as a flow's run left them (T7.6).</summary>
    ValueTask SetVariablesAsync(WorkspaceId workspace, Guid session, JsonElement variables, CancellationToken ct);

    /// <summary>The transcript, in order.</summary>
    ValueTask<IReadOnlyList<Message>> ReadMessagesAsync(WorkspaceId workspace, Guid session, CancellationToken ct);

    /// <summary>Appends a message once: a message of that identifier already written is not written again, so that a follower that is replaced
    /// writes each row once.</summary>
    ValueTask<bool> AppendOnceAsync(WorkspaceId workspace, Message message, CancellationToken ct);
}

/// <summary>The links of runs.</summary>
public interface IRunLinkStore
{
    /// <summary>Starts a run's record in one transaction: adds the session when it is new, takes it for the run (when there is one), appends the
    /// user's message and writes the link. False, with nothing written, when the session is busy.</summary>
    ValueTask<bool> BeginAsync(RunLink link, Message? userMessage, Session? newSession, CancellationToken ct);

    /// <summary>A run's link; null when the workspace has none.</summary>
    ValueTask<RunLink?> GetAsync(WorkspaceId workspace, RunId run, CancellationToken ct);

    /// <summary>Records how a run ended, once.</summary>
    ValueTask FinishAsync(WorkspaceId workspace, RunId run, string status, DateTimeOffset at, decimal? cost, CancellationToken ct);

    /// <summary>Records the component's own reference of a run once it has started: a flow's instance (T7.6).</summary>
    ValueTask SetComponentRefAsync(WorkspaceId workspace, RunId run, string componentRef, CancellationToken ct);

    /// <summary>The runs of an app, newest first.</summary>
    ValueTask<IReadOnlyList<RunLink>> ListByAppAsync(WorkspaceId workspace, Guid app, int limit, CancellationToken ct);

    /// <summary>The runs of a design, newest first.</summary>
    ValueTask<IReadOnlyList<RunLink>> ListByDesignAsync(WorkspaceId workspace, Guid design, int limit, CancellationToken ct);

    /// <summary>The runs someone started, newest first.</summary>
    ValueTask<IReadOnlyList<RunLink>> ListByStarterAsync(WorkspaceId workspace, string startedBy, int limit, CancellationToken ct);
}

/// <summary>The apps on Studio's schema, under the workspace's row-level security.</summary>
public sealed class PostgreSqlAppStore(StudioDataSource source) : IAppStore
{
    private const string Columns = "id, workspace_id, solution_id, design_id, slug, name, kind, live_version, access, state, settings, owner_user_id, created_at, updated_at";

    /// <inheritdoc />
    public async ValueTask<bool> AddAsync(App app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var tx = await source.BeginForAsync(app.Workspace, ct);
        await using var command = tx.Command($"""
            INSERT INTO prism_studio.apps ({Columns}) VALUES (@id, @w, @sol, @des, @slug, @name, @kind, @live, @access, @state, @settings, @owner, @created, @updated)
            ON CONFLICT (workspace_id, slug) DO NOTHING
            """);
        Bind(command, app);
        var added = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    private static void Bind(NpgsqlCommand command, App app)
    {
        command.Parameters.AddWithValue("id", app.Id);
        command.Parameters.AddWithValue("w", app.Workspace.Value);
        command.Parameters.AddWithValue("sol", app.SolutionId);
        command.Parameters.AddWithValue("des", app.DesignId);
        command.Parameters.AddWithValue("slug", app.Slug);
        command.Parameters.AddWithValue("name", app.Name);
        command.Parameters.AddWithValue("kind", AppKinds.Name(app.Kind));
        command.Parameters.AddWithValue("live", (object?)app.LiveVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("access", AppKinds.Name(app.Access));
        command.Parameters.AddWithValue("state", app.Disabled ? "disabled" : "enabled");
        command.Parameters.Add(new NpgsqlParameter("settings", NpgsqlDbType.Jsonb) { Value = app.Settings.GetRawText() });
        command.Parameters.AddWithValue("owner", app.OwnerUserId);
        command.Parameters.AddWithValue("created", app.CreatedAt);
        command.Parameters.AddWithValue("updated", app.UpdatedAt);
    }

    /// <inheritdoc />
    public ValueTask<App?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct) => FindAsync(workspace, "id = @k", id, ct);

    /// <inheritdoc />
    public ValueTask<App?> FindBySlugAsync(WorkspaceId workspace, string slug, CancellationToken ct) => FindAsync(workspace, "slug = @k", slug, ct);

    private async ValueTask<App?> FindAsync(WorkspaceId workspace, string where, object key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"SELECT {Columns} FROM prism_studio.apps WHERE workspace_id = @w AND {where}");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("k", key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return App.Restore(reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
            AppKinds.Parse<AppKind>(reader.GetString(6)), reader.IsDBNull(7) ? null : reader.GetInt32(7), AppKinds.Parse<AppAccess>(reader.GetString(8)),
            reader.GetString(9) == "disabled", JsonElement.Parse(reader.GetString(10)), reader.GetGuid(11), reader.GetFieldValue<DateTimeOffset>(12),
            reader.GetFieldValue<DateTimeOffset>(13));
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(App app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(app);
        await using var tx = await source.BeginForAsync(app.Workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.apps SET name = @name, live_version = @live, access = @access, state = @state, settings = @settings, updated_at = @updated
             WHERE workspace_id = @w AND id = @id
            """);
        Bind(command, app);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}

/// <summary>The sessions and transcripts on Studio's schema.</summary>
public sealed class PostgreSqlSessionStore(StudioDataSource source, TimeProvider time) : ISessionStore
{
    /// <inheritdoc />
    public async ValueTask AddAsync(Session session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var tx = await source.BeginForAsync(session.Workspace, ct);
        await InsertAsync(tx, session, session.CreatedAt == default ? time.GetUtcNow() : session.CreatedAt, ct);
        await tx.CommitAsync(ct);
    }

    internal static async ValueTask InsertAsync(StudioTransaction tx, Session session, DateTimeOffset at, CancellationToken ct)
    {
        await using var command = tx.Command("""
            INSERT INTO prism_studio.sessions (id, workspace_id, app_id, user_id, visitor_id, title, component_session, variables, created_at, last_activity_at)
            VALUES (@id, @w, @app, @user, @visitor, @title, @component, @variables, @at, @at)
            """);
        command.Parameters.AddWithValue("id", session.Id);
        command.Parameters.AddWithValue("w", session.Workspace.Value);
        command.Parameters.AddWithValue("app", session.App);
        command.Parameters.AddWithValue("user", session.Party is SessionParty.User u ? u.Id : DBNull.Value);
        command.Parameters.AddWithValue("visitor", session.Party is SessionParty.Visitor v ? v.Id : DBNull.Value);
        command.Parameters.AddWithValue("title", (object?)session.Title ?? DBNull.Value);
        command.Parameters.AddWithValue("component", (object?)session.ComponentSession ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter("variables", NpgsqlDbType.Jsonb) { Value = session.Variables.GetRawText() });
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<Session?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            SELECT app_id, user_id, visitor_id, title, component_session, variables, busy_run, message_count, created_at, last_activity_at, pinned, title_by_user
              FROM prism_studio.sessions WHERE workspace_id = @w AND id = @id
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        SessionParty party = reader.IsDBNull(1) ? new SessionParty.Visitor(reader.GetString(2)) : new SessionParty.User(reader.GetGuid(1));
        return new Session(id, workspace, reader.GetGuid(0), party)
        {
            Title = reader.IsDBNull(3) ? null : reader.GetString(3),
            ComponentSession = reader.IsDBNull(4) ? null : reader.GetString(4),
            Variables = JsonElement.Parse(reader.GetString(5)),
            BusyRun = reader.IsDBNull(6) ? null : reader.GetString(6),
            MessageCount = reader.GetInt32(7),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(8),
            LastActivityAt = reader.GetFieldValue<DateTimeOffset>(9),
            Pinned = reader.GetBoolean(10),
            TitleByUser = reader.GetBoolean(11),
        };
    }

    /// <inheritdoc />
    public async ValueTask SetVariablesAsync(WorkspaceId workspace, Guid session, JsonElement variables, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("UPDATE prism_studio.sessions SET variables = @variables WHERE workspace_id = @w AND id = @id");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.Add(new NpgsqlParameter("variables", NpgsqlDbType.Jsonb) { Value = variables.GetRawText() });
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryTakeAsync(WorkspaceId workspace, Guid session, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var taken = await TakeAsync(tx, workspace, session, run, time.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        return taken;
    }

    internal static async ValueTask<bool> TakeAsync(StudioTransaction tx, WorkspaceId workspace, Guid session, RunId run, DateTimeOffset at, CancellationToken ct)
    {
        await using var command = tx.Command("""
            UPDATE prism_studio.sessions SET busy_run = @r, last_activity_at = @at WHERE workspace_id = @w AND id = @id AND busy_run IS NULL
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("at", at);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(WorkspaceId workspace, Guid session, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("UPDATE prism_studio.sessions SET busy_run = NULL WHERE workspace_id = @w AND id = @id AND busy_run = @r");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("r", run.Value);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask SetComponentSessionAsync(WorkspaceId workspace, Guid session, string componentSession, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.sessions SET component_session = @c WHERE workspace_id = @w AND id = @id AND component_session IS NULL
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("c", componentSession);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> AppendOnceAsync(WorkspaceId workspace, Message message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var exists = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.messages WHERE workspace_id = @w AND session_id = @s AND id = @id)"))
        {
            exists.Parameters.AddWithValue("w", workspace.Value);
            exists.Parameters.AddWithValue("s", message.Session);
            exists.Parameters.AddWithValue("id", message.Id);
            if ((bool)(await exists.ExecuteScalarAsync(ct))!)
            {
                return false;
            }
        }

        await AppendAsync(tx, workspace, message, time.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    internal static async ValueTask AppendAsync(StudioTransaction tx, WorkspaceId workspace, Message message, DateTimeOffset at, CancellationToken ct)
    {
        await using var command = tx.Command("""
            WITH next AS (
                UPDATE prism_studio.sessions SET message_count = message_count + 1, last_activity_at = @at WHERE workspace_id = @w AND id = @s RETURNING message_count)
            INSERT INTO prism_studio.messages (id, workspace_id, session_id, ordinal, role, text, run_id, created_at, attachments, citations, usage)
            SELECT @id, @w, @s, next.message_count, @role, @text, @run, @at, @attachments, @citations, @usage FROM next
            """);
        command.Parameters.AddWithValue("id", message.Id);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", message.Session);
        command.Parameters.AddWithValue("role", message.Role);
        command.Parameters.AddWithValue("text", message.Text);
        command.Parameters.AddWithValue("run", (object?)message.Run?.Value ?? DBNull.Value);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.Add(new NpgsqlParameter("attachments", NpgsqlDbType.Jsonb)
        {
            Value = message.Attachments.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(message.Attachments, MessageJson),
        });
        command.Parameters.Add(new NpgsqlParameter("citations", NpgsqlDbType.Jsonb) { Value = (object?)message.Citations?.GetRawText() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("usage", NpgsqlDbType.Jsonb) { Value = (object?)message.Usage?.GetRawText() ?? DBNull.Value });
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException($"The session {message.Session} does not exist in the workspace.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Message>> ReadMessagesAsync(WorkspaceId workspace, Guid session, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"""
            SELECT {MessageColumns} FROM prism_studio.messages WHERE workspace_id = @w AND session_id = @s ORDER BY ordinal
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", session);
        var messages = new List<Message>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            messages.Add(ReadMessage(reader, session));
        }

        return messages;
    }

    /// <summary>The columns <see cref="ReadMessage"/> reads, in order.</summary>
    internal const string MessageColumns = "id, ordinal, role, text, run_id, created_at, attachments, citations, usage, feedback, feedback_comment, suggestions";

    /// <summary>The JSON of what a message carries.</summary>
    internal static readonly JsonSerializerOptions MessageJson = new(JsonSerializerDefaults.Web);

    /// <summary>A message from a row of <see cref="MessageColumns"/>.</summary>
    internal static Message ReadMessage(NpgsqlDataReader reader, Guid session) =>
        new(reader.GetGuid(0), session, reader.GetString(2), reader.GetString(3))
        {
            Ordinal = reader.GetInt32(1),
            Run = reader.IsDBNull(4) ? null : new RunId(reader.GetString(4)),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(5),
            Attachments = reader.IsDBNull(6) ? [] : JsonSerializer.Deserialize<List<MessageAttachment>>(reader.GetString(6), MessageJson) ?? [],
            Citations = reader.IsDBNull(7) ? null : JsonElement.Parse(reader.GetString(7)),
            Usage = reader.IsDBNull(8) ? null : JsonElement.Parse(reader.GetString(8)),
            Feedback = reader.IsDBNull(9) ? null : reader.GetInt16(9),
            FeedbackComment = reader.IsDBNull(10) ? null : reader.GetString(10),
            Suggestions = reader.IsDBNull(11) ? [] : JsonSerializer.Deserialize<List<string>>(reader.GetString(11), MessageJson) ?? [],
        };
}

/// <summary>The links of runs on Studio's schema.</summary>
public sealed class PostgreSqlRunLinkStore(StudioDataSource source, TimeProvider time) : IRunLinkStore
{
    private const string Columns = "run_id, component, component_ref, app_id, design_id, design_version_id, artefact_kind, artefact_name, artefact_version, session_id, "
                                   + "mode, trigger, started_by_kind, started_by, started_at, final_status, finished_at, cost, version";

    /// <inheritdoc />
    public async ValueTask<bool> BeginAsync(RunLink link, Message? userMessage, Session? newSession, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        var at = link.StartedAt == default ? time.GetUtcNow() : link.StartedAt;
        await using var tx = await source.BeginForAsync(link.Workspace, ct);
        if (newSession is not null)
        {
            await PostgreSqlSessionStore.InsertAsync(tx, newSession, newSession.CreatedAt == default ? at : newSession.CreatedAt, ct);
        }

        if (link.Session is { } session && !await PostgreSqlSessionStore.TakeAsync(tx, link.Workspace, session, link.Run, at, ct))
        {
            return false;
        }

        if (userMessage is not null)
        {
            await PostgreSqlSessionStore.AppendAsync(tx, link.Workspace, userMessage with { Run = link.Run }, at, ct);
        }

        await using var command = tx.Command($"""
            INSERT INTO prism_studio.run_links (workspace_id, {Columns})
            VALUES (@w, @run, @component, @ref, @app, @design, @version, @kind, @name, @artefact_version, @session, @mode, @trigger, @by_kind, @by, @at, NULL, NULL, NULL, @number)
            """);
        command.Parameters.AddWithValue("w", link.Workspace.Value);
        command.Parameters.AddWithValue("run", link.Run.Value);
        command.Parameters.AddWithValue("component", AppKinds.Name(link.Component));
        command.Parameters.AddWithValue("ref", link.ComponentRef);
        command.Parameters.AddWithValue("app", (object?)link.App ?? DBNull.Value);
        command.Parameters.AddWithValue("design", link.Design);
        command.Parameters.AddWithValue("version", (object?)link.DesignVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("kind", link.Artefact.Kind == ArtefactKind.Workflow ? "workflow" : "agent");
        command.Parameters.AddWithValue("name", link.Artefact.Name);
        command.Parameters.AddWithValue("artefact_version", link.Artefact.Version);
        command.Parameters.AddWithValue("session", (object?)link.Session ?? DBNull.Value);
        command.Parameters.AddWithValue("mode", AppKinds.Name(link.Mode));
        command.Parameters.AddWithValue("trigger", AppKinds.Name(link.Trigger));
        command.Parameters.AddWithValue("by_kind", link.StartedByKind);
        command.Parameters.AddWithValue("by", link.StartedBy);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("number", (object?)link.Version ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask SetComponentRefAsync(WorkspaceId workspace, RunId run, string componentRef, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentRef);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("UPDATE prism_studio.run_links SET component_ref = @ref WHERE workspace_id = @w AND run_id = @run");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("run", run.Value);
        command.Parameters.AddWithValue("ref", componentRef);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<RunLink?> GetAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        var found = await QueryAsync(workspace, "run_id = @k", run.Value, 1, ct);
        return found.Count == 0 ? null : found[0];
    }

    /// <inheritdoc />
    public async ValueTask FinishAsync(WorkspaceId workspace, RunId run, string status, DateTimeOffset at, decimal? cost, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.run_links SET final_status = @s, finished_at = @at, cost = @cost WHERE workspace_id = @w AND run_id = @r AND final_status IS NULL
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("s", status);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("cost", (object?)cost ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunLink>> ListByAppAsync(WorkspaceId workspace, Guid app, int limit, CancellationToken ct) => QueryAsync(workspace, "app_id = @k", app, limit, ct);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunLink>> ListByDesignAsync(WorkspaceId workspace, Guid design, int limit, CancellationToken ct) => QueryAsync(workspace, "design_id = @k", design, limit, ct);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunLink>> ListByStarterAsync(WorkspaceId workspace, string startedBy, int limit, CancellationToken ct) =>
        QueryAsync(workspace, "started_by = @k", startedBy, limit, ct);

    /// <summary>The text of a list query, for its plan to be checked.</summary>
    internal static string ListQuery(string where) =>
        $"SELECT {Columns} FROM prism_studio.run_links WHERE workspace_id = @w AND {where} ORDER BY started_at DESC LIMIT @limit";

    private async ValueTask<IReadOnlyList<RunLink>> QueryAsync(WorkspaceId workspace, string where, object key, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command(ListQuery(where));
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var links = new List<RunLink>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            links.Add(new RunLink(new RunId(reader.GetString(0)), workspace, AppKinds.Parse<RunComponent>(reader.GetString(1)), reader.GetString(2))
            {
                App = reader.IsDBNull(3) ? null : reader.GetGuid(3),
                Design = reader.GetGuid(4),
                DesignVersion = reader.IsDBNull(5) ? null : reader.GetGuid(5),
                Artefact = new ArtefactRef(reader.GetString(6) == "workflow" ? ArtefactKind.Workflow : ArtefactKind.Agent, reader.GetString(7), reader.GetString(8)),
                Session = reader.IsDBNull(9) ? null : reader.GetGuid(9),
                Mode = AppKinds.Parse<RunMode>(reader.GetString(10)),
                Trigger = AppKinds.Parse<RunTrigger>(reader.GetString(11)),
                StartedByKind = reader.GetString(12),
                StartedBy = reader.GetString(13),
                StartedAt = reader.GetFieldValue<DateTimeOffset>(14),
                FinalStatus = reader.IsDBNull(15) ? null : reader.GetString(15),
                FinishedAt = reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
                Cost = reader.IsDBNull(17) ? null : reader.GetDecimal(17),
                Version = reader.IsDBNull(18) ? null : reader.GetInt32(18),
            });
        }

        return links;
    }
}
