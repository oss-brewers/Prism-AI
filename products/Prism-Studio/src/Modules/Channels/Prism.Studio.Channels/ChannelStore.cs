using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Channels;

/// <summary>Where a channel's connection stands, kept with it.</summary>
/// <param name="State"><c>idle</c>, <c>connected</c>, <c>reconnecting</c> or <c>failed</c>.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ChannelRuntime(string State, DateTimeOffset UpdatedAt)
{
    /// <summary>The last error.</summary>
    public string? LastError { get; init; }

    /// <summary>When the connection was made.</summary>
    public DateTimeOffset? ConnectedAt { get; init; }

    /// <summary>When the next attempt is made.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>As the routes show it.</summary>
    public ChannelRuntimeView ToView() => new(State, UpdatedAt) { LastError = LastError, ConnectedAt = ConnectedAt, NextAttemptAt = NextAttemptAt };
}

/// <summary>A channel (L02, section 6): an app of kind <c>channel</c> on a chat platform, with its settings, the name of the workspace's secret that
/// holds its secret settings, and how it answers in groups and who a sender is.</summary>
/// <param name="Id">The channel.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="App">The app that answers.</param>
/// <param name="Platform">The platform.</param>
/// <param name="Name">Its name.</param>
public sealed record Channel(Guid Id, WorkspaceId Workspace, Guid App, string Platform, string Name)
{
    /// <summary>The settings, without the secret ones.</summary>
    public JsonElement Settings { get; init; } = JsonElement.Parse("{}");

    /// <summary>The workspace's secret that holds the secret settings, as one JSON object; null without any.</summary>
    public string? SecretName { get; init; }

    /// <summary>The names of the secret settings kept.</summary>
    public IReadOnlyList<string> SecretSettings { get; init; } = [];

    /// <summary>Whether it answers.</summary>
    public bool Enabled { get; init; }

    /// <summary><c>mention</c> or <c>all</c>.</summary>
    public string GroupMode { get; init; } = ChannelModes.Mention;

    /// <summary><c>visitor</c> or <c>directory</c>.</summary>
    public string Identity { get; init; } = ChannelModes.Visitor;

    /// <summary>Where its connection stands.</summary>
    public ChannelRuntime Runtime { get; init; } = new("idle", DateTimeOffset.UnixEpoch);

    /// <summary>Who made it.</summary>
    public string CreatedBy { get; init; } = string.Empty;

    /// <summary>When it was made.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>The path a platform sends its calls to.</summary>
    public string WebhookPath => $"/api/v1/hooks/channels/{Id}";

    /// <summary>As the routes show it.</summary>
    public ChannelView ToView() => new(Id, Name, Platform, App, Settings, Enabled, GroupMode, Identity, SecretSettings, WebhookPath, Runtime.ToView(), CreatedAt, UpdatedAt);
}

/// <summary>The values of a channel's modes.</summary>
public static class ChannelModes
{
    /// <summary>In a group, only a message that mentions the app.</summary>
    public const string Mention = "mention";

    /// <summary>In a group, every message.</summary>
    public const string All = "all";

    /// <summary>A sender is a visitor of the app.</summary>
    public const string Visitor = "visitor";

    /// <summary>A sender is the member with the platform directory's address.</summary>
    public const string Directory = "directory";
}

/// <summary>A conversation of a platform and the session that answers it.</summary>
/// <param name="Id">The row.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Key">The conversation at the platform.</param>
/// <param name="Session">The app's session; null until its first turn.</param>
public sealed record ChannelConversation(Guid Id, Guid Channel, string Key, Guid? Session);

/// <summary>The channels of the workspaces and their conversations on <c>prism_studio.channels</c> and <c>channel_conversations</c>.</summary>
public sealed class ChannelStore(StudioDataSource source, TimeProvider time)
{
    private const string Columns = """
        id, workspace_id, app_id, platform, name, settings::text, secret_name, secret_settings, enabled, group_mode, identity,
        runtime_state, runtime_error, runtime_connected_at, runtime_next_attempt_at, runtime_updated_at, created_by, created_at, updated_at
        """;

    /// <summary>The channels of a workspace, by name.</summary>
    public async Task<IReadOnlyList<Channel>> ListAsync(WorkspaceId workspace, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.channels WHERE workspace_id = @w ORDER BY name LIMIT @limit");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("limit", limit);
        return await ReadAsync(read, ct);
    }

    /// <summary>A channel; null when the workspace has none.</summary>
    public async Task<Channel?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.channels WHERE workspace_id = @w AND id = @id");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("id", id);
        return (await ReadAsync(read, ct)) is [var found, ..] ? found : null;
    }

    /// <summary>The workspace of an enabled channel, by its identifier alone; null for an unknown or disabled one.</summary>
    public async Task<WorkspaceId?> WorkspaceOfAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT prism_studio.channel_workspace(@id)");
        read.Parameters.AddWithValue("id", id);
        return await read.ExecuteScalarAsync(ct) is string workspace ? new WorkspaceId(workspace) : null;
    }

    /// <summary>The enabled channels of every workspace.</summary>
    public async Task<IReadOnlyList<(Guid Id, WorkspaceId Workspace, string Platform)>> EnabledAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT id, workspace_id, platform FROM prism_studio.enabled_channels()");
        await using var reader = await read.ExecuteReaderAsync(ct);
        var found = new List<(Guid, WorkspaceId, string)>();
        while (await reader.ReadAsync(ct))
        {
            found.Add((reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetString(2)));
        }

        return found;
    }

    /// <summary>Adds a channel; false when the workspace has a channel of that name.</summary>
    public async Task<bool> AddAsync(Channel channel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await using var tx = await source.BeginForAsync(channel.Workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.channels (id, workspace_id, app_id, platform, name, settings, secret_name, secret_settings, enabled, group_mode, identity,
                                               runtime_updated_at, created_by, created_at, updated_at)
            VALUES (@id, @w, @app, @platform, @name, @settings, @secret, @secrets, false, @group, @identity, @now, @by, @now, @now)
            ON CONFLICT (workspace_id, name) DO NOTHING
            """);
        Bind(insert, channel);
        insert.Parameters.AddWithValue("platform", channel.Platform);
        insert.Parameters.AddWithValue("by", channel.CreatedBy);
        var added = await insert.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    /// <summary>Writes a channel's name, app, settings, secret and modes; false when another channel of the workspace has the name.</summary>
    public async Task<bool> UpdateAsync(Channel channel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await using var tx = await source.BeginForAsync(channel.Workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.channels SET app_id = @app, name = @name, settings = @settings, secret_name = @secret, secret_settings = @secrets, group_mode = @group,
                   identity = @identity, updated_at = @now
             WHERE workspace_id = @w AND id = @id
               AND NOT EXISTS (SELECT 1 FROM prism_studio.channels o WHERE o.workspace_id = @w AND o.name = @name AND o.id <> @id)
            """);
        Bind(update, channel);
        var updated = await update.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return updated;
    }

    /// <summary>Enables or disables a channel; a disabled one's connection stands idle.</summary>
    public async Task EnableAsync(WorkspaceId workspace, Guid id, bool enabled, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.channels SET enabled = @enabled, updated_at = @now,
                   runtime_state = CASE WHEN @enabled THEN runtime_state ELSE 'idle' END,
                   runtime_error = CASE WHEN @enabled THEN runtime_error ELSE NULL END,
                   runtime_updated_at = CASE WHEN @enabled THEN runtime_updated_at ELSE @now END
             WHERE workspace_id = @w AND id = @id
            """);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("enabled", enabled);
        update.Parameters.AddWithValue("now", time.GetUtcNow());
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Deletes a channel and its conversations; false when the workspace has none.</summary>
    public async Task<bool> DeleteAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.channels WHERE workspace_id = @w AND id = @id");
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("id", id);
        var deleted = await delete.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Records where a channel's connection stands.</summary>
    public async Task RecordAsync(WorkspaceId workspace, Guid id, ChannelRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.channels SET runtime_state = @state, runtime_error = @error, runtime_connected_at = @connected, runtime_next_attempt_at = @next,
                   runtime_updated_at = @at
             WHERE workspace_id = @w AND id = @id
            """);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("state", runtime.State);
        update.Parameters.AddWithValue("error", (object?)Cut(runtime.LastError, 1000) ?? DBNull.Value);
        update.Parameters.AddWithValue("connected", (object?)runtime.ConnectedAt ?? DBNull.Value);
        update.Parameters.AddWithValue("next", (object?)runtime.NextAttemptAt ?? DBNull.Value);
        update.Parameters.AddWithValue("at", runtime.UpdatedAt);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The conversation of a platform's key, made when it is new.</summary>
    public async Task<ChannelConversation> ConversationAsync(WorkspaceId workspace, Guid channel, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var upsert = tx.Command("""
            INSERT INTO prism_studio.channel_conversations (id, workspace_id, channel_id, conversation_key, created_at, last_message_at)
            VALUES (@id, @w, @channel, @key, @now, @now)
            ON CONFLICT (channel_id, conversation_key) DO UPDATE SET last_message_at = EXCLUDED.last_message_at
            RETURNING id, session_id
            """);
        upsert.Parameters.AddWithValue("id", Guid.CreateVersion7(time.GetUtcNow()));
        upsert.Parameters.AddWithValue("w", workspace.Value);
        upsert.Parameters.AddWithValue("channel", channel);
        upsert.Parameters.AddWithValue("key", key);
        upsert.Parameters.AddWithValue("now", time.GetUtcNow());
        ChannelConversation conversation;
        await using (var reader = await upsert.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            conversation = new ChannelConversation(reader.GetGuid(0), channel, key, reader.IsDBNull(1) ? null : reader.GetGuid(1));
        }

        await tx.CommitAsync(ct);
        return conversation;
    }

    /// <summary>Records the session of a conversation, once.</summary>
    public async Task SetSessionAsync(WorkspaceId workspace, Guid conversation, Guid session, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("UPDATE prism_studio.channel_conversations SET session_id = @s WHERE workspace_id = @w AND id = @id AND session_id IS DISTINCT FROM @s");
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", conversation);
        update.Parameters.AddWithValue("s", session);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The member of the workspace with an address, and their role; null when nobody of the workspace has it.</summary>
    public async Task<(Guid User, WorkspaceRole Role)?> MemberByEmailAsync(WorkspaceId workspace, string email, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT u.id, prism_studio.role_of(u.id, @w) FROM prism_studio.users u
             WHERE u.email = @email AND u.status = 'Active' AND u.email_confirmed
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("email", email.Trim());
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) && !reader.IsDBNull(1) ? (reader.GetGuid(0), Enum.Parse<WorkspaceRole>(reader.GetString(1), ignoreCase: true)) : null;
    }

    private void Bind(NpgsqlCommand command, Channel channel)
    {
        command.Parameters.AddWithValue("id", channel.Id);
        command.Parameters.AddWithValue("w", channel.Workspace.Value);
        command.Parameters.AddWithValue("app", channel.App);
        command.Parameters.AddWithValue("name", channel.Name);
        command.Parameters.Add(new NpgsqlParameter("settings", NpgsqlDbType.Jsonb) { Value = channel.Settings.GetRawText() });
        command.Parameters.AddWithValue("secret", (object?)channel.SecretName ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter("secrets", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = channel.SecretSettings.ToArray() });
        command.Parameters.AddWithValue("group", channel.GroupMode);
        command.Parameters.AddWithValue("identity", channel.Identity);
        command.Parameters.AddWithValue("now", time.GetUtcNow());
    }

    private static async Task<IReadOnlyList<Channel>> ReadAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var channels = new List<Channel>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            channels.Add(new Channel(reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetGuid(2), reader.GetString(3), reader.GetString(4))
            {
                Settings = JsonElement.Parse(reader.GetString(5)),
                SecretName = reader.IsDBNull(6) ? null : reader.GetString(6),
                SecretSettings = reader.GetFieldValue<string[]>(7),
                Enabled = reader.GetBoolean(8),
                GroupMode = reader.GetString(9),
                Identity = reader.GetString(10),
                Runtime = new ChannelRuntime(reader.GetString(11), reader.GetFieldValue<DateTimeOffset>(15))
                {
                    LastError = reader.IsDBNull(12) ? null : reader.GetString(12),
                    ConnectedAt = reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
                    NextAttemptAt = reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
                },
                CreatedBy = reader.GetString(16),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(17),
                UpdatedAt = reader.GetFieldValue<DateTimeOffset>(18),
            });
        }

        return channels;
    }

    private static string? Cut(string? text, int length) => text is null || text.Length <= length ? text : text[..length];
}
