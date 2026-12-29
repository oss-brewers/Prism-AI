using System.Security.Cryptography;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>A file uploaded to a chat app (T9.1; moved from the Conversations module, apart from its app): its uploader's for one app, unbound
/// until a turn names it, and then its session's alone.</summary>
/// <param name="Id">The attachment, which a turn names as its <c>blob</c>.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="App">The app it was uploaded to.</param>
/// <param name="Party">Who uploaded it.</param>
/// <param name="Name">Its file name, without a path.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Hash">The SHA-256 of its bytes, which name its blob.</param>
public sealed record ChatAttachment(Guid Id, WorkspaceId Workspace, Guid App, SessionParty Party, string Name, string MediaType, long SizeBytes, string Hash)
{
    /// <summary>The session of the turn that first named it; null while unbound.</summary>
    public Guid? Session { get; init; }

    /// <summary>When it was uploaded.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The attachment as a message carries it.</summary>
    public MessageAttachment AsMessage() => new(Id.ToString(), Name, MediaType, SizeBytes);
}

/// <summary>The attachments of chat apps and their blobs.</summary>
public interface IAttachmentStore
{
    /// <summary>Adds an attachment and its bytes as a blob, counted by reference.</summary>
    ValueTask AddAsync(ChatAttachment attachment, ReadOnlyMemory<byte> content, CancellationToken ct);

    /// <summary>An attachment; null when the workspace has none.</summary>
    ValueTask<ChatAttachment?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct);

    /// <summary>Binds attachments to the session of a turn: each must be the party's, for the app, and unbound or already the session's. Null,
    /// with nothing bound, when any is not.</summary>
    ValueTask<IReadOnlyList<ChatAttachment>?> BindAsync(WorkspaceId workspace, Guid app, SessionParty party, Guid session, IReadOnlyList<Guid> ids, CancellationToken ct);

    /// <summary>The bytes of a blob of the workspace; null when it has none.</summary>
    ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string hash, CancellationToken ct);

    /// <summary>The attachments of a session.</summary>
    ValueTask<IReadOnlyList<ChatAttachment>> ListForSessionAsync(WorkspaceId workspace, Guid session, CancellationToken ct);

    /// <summary>Deletes the attachments no turn named that were uploaded before a time, with the blobs no one else counts; how many.</summary>
    ValueTask<int> DeleteUnboundAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken ct);
}

/// <summary>The attachments on Studio's schema: rows in <c>attachments</c>, bytes in <c>blobs</c> (L02, section 5).</summary>
public sealed class PostgreSqlAttachmentStore(StudioDataSource source) : IAttachmentStore
{
    private const string Columns = "id, app_id, session_id, user_id, visitor_id, name, media_type, size_bytes, blob_hash, created_at";

    /// <summary>The SHA-256 of bytes, as a blob is named.</summary>
    public static string HashOf(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <inheritdoc />
    public async ValueTask AddAsync(ChatAttachment attachment, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        await using var tx = await source.BeginForAsync(attachment.Workspace, ct);
        await using (var blob = tx.Command("""
            INSERT INTO prism_studio.blobs (workspace_id, hash, size_bytes, media_type, content, reference_count, created_at)
            VALUES (@w, @hash, @size, @media, @content, 1, @at)
            ON CONFLICT (workspace_id, hash) DO UPDATE SET reference_count = prism_studio.blobs.reference_count + 1
            """))
        {
            blob.Parameters.AddWithValue("w", attachment.Workspace.Value);
            blob.Parameters.AddWithValue("hash", attachment.Hash);
            blob.Parameters.AddWithValue("size", attachment.SizeBytes);
            blob.Parameters.AddWithValue("media", attachment.MediaType);
            blob.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Bytea) { Value = content.ToArray() });
            blob.Parameters.AddWithValue("at", attachment.CreatedAt);
            await blob.ExecuteNonQueryAsync(ct);
        }

        await using (var row = tx.Command($"""
            INSERT INTO prism_studio.attachments (workspace_id, {Columns}) VALUES (@w, @id, @app, NULL, @user, @visitor, @name, @media, @size, @hash, @at)
            """))
        {
            row.Parameters.AddWithValue("w", attachment.Workspace.Value);
            row.Parameters.AddWithValue("id", attachment.Id);
            row.Parameters.AddWithValue("app", attachment.App);
            row.Parameters.AddWithValue("user", attachment.Party is SessionParty.User u ? u.Id : DBNull.Value);
            row.Parameters.AddWithValue("visitor", attachment.Party is SessionParty.Visitor v ? v.Id : DBNull.Value);
            row.Parameters.AddWithValue("name", attachment.Name);
            row.Parameters.AddWithValue("media", attachment.MediaType);
            row.Parameters.AddWithValue("size", attachment.SizeBytes);
            row.Parameters.AddWithValue("hash", attachment.Hash);
            row.Parameters.AddWithValue("at", attachment.CreatedAt);
            await row.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<ChatAttachment?> GetAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"SELECT {Columns} FROM prism_studio.attachments WHERE workspace_id = @w AND id = @id");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader, workspace) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ChatAttachment>?> BindAsync(WorkspaceId workspace, Guid app, SessionParty party, Guid session, IReadOnlyList<Guid> ids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(party);
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.Distinct().ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"""
            UPDATE prism_studio.attachments SET session_id = @s
             WHERE workspace_id = @w AND app_id = @app AND id = ANY(@ids) AND (session_id IS NULL OR session_id = @s)
               AND {(party is SessionParty.User ? "user_id = @party" : "visitor_id = @party")}
            RETURNING {Columns}
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("app", app);
        command.Parameters.AddWithValue("s", session);
        command.Parameters.AddWithValue("ids", wanted);
        command.Parameters.AddWithValue("party", party is SessionParty.User user ? user.Id : ((SessionParty.Visitor)party).Id);
        var bound = new List<ChatAttachment>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                bound.Add(Read(reader, workspace));
            }
        }

        if (bound.Count != wanted.Length)
        {
            await tx.Transaction.RollbackAsync(ct);
            return null;
        }

        await tx.CommitAsync(ct);
        return [.. wanted.Select(id => bound.First(b => b.Id == id))];
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string hash, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT content FROM prism_studio.blobs WHERE workspace_id = @w AND hash = @h");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("h", hash);
        return await command.ExecuteScalarAsync(ct) as byte[];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ChatAttachment>> ListForSessionAsync(WorkspaceId workspace, Guid session, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command($"SELECT {Columns} FROM prism_studio.attachments WHERE workspace_id = @w AND session_id = @s ORDER BY created_at");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", session);
        var found = new List<ChatAttachment>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(Read(reader, workspace));
        }

        return found;
    }

    /// <inheritdoc />
    public async ValueTask<int> DeleteUnboundAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var deleted = await DeleteAsync(tx, workspace, "session_id IS NULL AND created_at < @before", c => c.Parameters.AddWithValue("before", before), ct);
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Deletes the attachments uploaded before a time (T11.6), and the blobs no one else counts.</summary>
    public async ValueTask<int> DeleteOlderAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var deleted = await DeleteAsync(tx, workspace, "created_at < @before", c => c.Parameters.AddWithValue("before", before), ct);
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Deletes a person's or a visitor's attachments (T11.6), and the blobs no one else counts.</summary>
    public async ValueTask<int> DeleteForPartyAsync(WorkspaceId workspace, Guid? user, string? visitor, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var deleted = await DeleteAsync(tx, workspace, "(user_id = @u OR visitor_id = @v)", c =>
        {
            c.Parameters.AddWithValue("u", (object?)user ?? DBNull.Value);
            c.Parameters.AddWithValue("v", (object?)visitor ?? DBNull.Value);
        }, ct);
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Deletes the attachments of an app inside the transaction that deletes it, and the blobs no one else counts.</summary>
    internal static ValueTask<int> DeleteForAppAsync(StudioTransaction tx, WorkspaceId workspace, Guid app, CancellationToken ct) =>
        DeleteAsync(tx, workspace, "app_id = @app", c => c.Parameters.AddWithValue("app", app), ct);

    /// <summary>Deletes the attachments of sessions inside a transaction, and the blobs no one else counts.</summary>
    internal static ValueTask<int> DeleteForSessionsAsync(StudioTransaction tx, WorkspaceId workspace, Guid[] sessions, CancellationToken ct) =>
        DeleteAsync(tx, workspace, "session_id = ANY(@sessions)", c => c.Parameters.AddWithValue("sessions", sessions), ct);

    private static async ValueTask<int> DeleteAsync(StudioTransaction tx, WorkspaceId workspace, string where, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        var hashes = new List<string>();
        await using (var gone = tx.Command($"DELETE FROM prism_studio.attachments WHERE workspace_id = @w AND {where} RETURNING blob_hash"))
        {
            gone.Parameters.AddWithValue("w", workspace.Value);
            bind(gone);
            await using var reader = await gone.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                hashes.Add(reader.GetString(0));
            }
        }

        if (hashes.Count == 0)
        {
            return 0;
        }

        foreach (var group in hashes.GroupBy(h => h, StringComparer.Ordinal))
        {
            await using var release = tx.Command("UPDATE prism_studio.blobs SET reference_count = reference_count - @n WHERE workspace_id = @w AND hash = @h");
            release.Parameters.AddWithValue("w", workspace.Value);
            release.Parameters.AddWithValue("h", group.Key);
            release.Parameters.AddWithValue("n", group.Count());
            await release.ExecuteNonQueryAsync(ct);
        }

        await using (var drop = tx.Command("DELETE FROM prism_studio.blobs WHERE workspace_id = @w AND hash = ANY(@hashes) AND reference_count <= 0"))
        {
            drop.Parameters.AddWithValue("w", workspace.Value);
            drop.Parameters.AddWithValue("hashes", hashes.Distinct(StringComparer.Ordinal).ToArray());
            await drop.ExecuteNonQueryAsync(ct);
        }

        return hashes.Count;
    }

    private static ChatAttachment Read(NpgsqlDataReader reader, WorkspaceId workspace) =>
        new(reader.GetGuid(0), workspace, reader.GetGuid(1), reader.IsDBNull(3) ? new SessionParty.Visitor(reader.GetString(4)) : new SessionParty.User(reader.GetGuid(3)),
            reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8))
        {
            Session = reader.IsDBNull(2) ? null : reader.GetGuid(2),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(9),
        };
}
