using System.Net.Sockets;
using Npgsql;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>Writes published artefacts (L04, section 7): <c>INSERT … ON CONFLICT DO NOTHING</c>, then, for a key that existed, the stored
/// hash must equal the new one. A different hash is a defect, never a race.</summary>
public sealed class PostgreSqlArtifactWriter(StudioDataSource source, TimeProvider time) : IPublishedArtifactWriter
{
    /// <inheritdoc />
    public async ValueTask<bool> AddAsync(PublishedArtefact artefact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        await using var tx = await source.BeginForAsync(artefact.Workspace, ct);
        var added = await AddAsync(tx, artefact, ct);
        await tx.CommitAsync(ct);
        return added;
    }

    /// <summary>Adds an artefact inside a transaction of the publication. False when it existed with the same content.</summary>
    /// <exception cref="ArtefactCollisionException">The key exists with other content.</exception>
    public async ValueTask<bool> AddAsync(StudioTransaction transaction, PublishedArtefact artefact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(artefact);
        await using (var insert = transaction.Command("""
            INSERT INTO prism_studio.published_artefacts
                (workspace_id, kind, name, version, schema, content, content_hash, design_version_id, published_at, test_expires_at)
            VALUES (@w, @k, @n, @v, @schema, @content, @hash, @dv, @now, @expires)
            ON CONFLICT (workspace_id, kind, name, version) DO NOTHING
            """))
        {
            Bind(insert, artefact);
            insert.Parameters.AddWithValue("schema", artefact.Schema);
            insert.Parameters.AddWithValue("content", artefact.Content.ToArray());
            insert.Parameters.AddWithValue("hash", artefact.ContentHash);
            insert.Parameters.AddWithValue("dv", (object?)artefact.DesignVersion?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("now", time.GetUtcNow());
            insert.Parameters.AddWithValue("expires", (object?)artefact.ExpiresAt ?? DBNull.Value);
            if (await insert.ExecuteNonQueryAsync(ct) == 1)
            {
                return true;
            }
        }

        await using var read = transaction.Command("SELECT content_hash FROM prism_studio.published_artefacts WHERE workspace_id = @w AND kind = @k AND name = @n AND version = @v");
        Bind(read, artefact);
        var stored = (string)(await read.ExecuteScalarAsync(ct))!;
        return stored == artefact.ContentHash ? false : throw new ArtefactCollisionException(artefact.Ref, stored, artefact.ContentHash);
    }

    private static void Bind(NpgsqlCommand command, PublishedArtefact artefact)
    {
        command.Parameters.AddWithValue("w", artefact.Workspace.Value);
        command.Parameters.AddWithValue("k", PostgreSqlArtifactReader.KindName(artefact.Ref.Kind));
        command.Parameters.AddWithValue("n", artefact.Ref.Name);
        command.Parameters.AddWithValue("v", artefact.Ref.Version);
    }
}

/// <summary>Reads published artefacts from the schema (L05, section 2), as the workspace that asks. A database that cannot be reached is
/// <see cref="ArtefactStoreUnavailableException"/>, never a null.</summary>
public sealed class PostgreSqlArtifactReader(StudioDataSource source) : IPublishedArtifactReader
{
    internal static string KindName(ArtefactKind kind) => kind switch
    {
        ArtefactKind.Agent => "agent",
        ArtefactKind.Workflow => "workflow",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return QueryAsync(workspace, """
            SELECT version, schema, content, content_hash, design_version_id, test_expires_at FROM prism_studio.published_artefacts
             WHERE workspace_id = @w AND kind = @k AND name = @n AND version = @v
            """, reference.Kind, reference.Name, reference.Version, ct);
    }

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pinnedName);
        if (!ArtefactNames.IsPinned(pinnedName))
        {
            return ValueTask.FromResult<PublishedArtefact?>(null);
        }

        // Exactly one row is the answer; two is a defect and answers null.
        return QueryAsync(workspace, """
            SELECT version, schema, content, content_hash, design_version_id, test_expires_at FROM prism_studio.published_artefacts
             WHERE workspace_id = @w AND kind = @k AND name = @n FETCH FIRST 2 ROWS ONLY
            """, ArtefactKind.Agent, pinnedName, version: null, ct);
    }

    /// <inheritdoc />
    public async ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        try
        {
            await using var tx = await source.BeginForAsync(workspace, ct);
            await using var command = tx.Command("SELECT content FROM prism_studio.blobs WHERE workspace_id = @w AND hash = @h");
            command.Parameters.AddWithValue("w", workspace.Value);
            command.Parameters.AddWithValue("h", hash);
            return await command.ExecuteScalarAsync(ct) is byte[] bytes ? new MemoryStream(bytes, writable: false) : null;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            throw new ArtefactStoreUnavailableException("The artefact store could not be reached.", exception);
        }
    }

    private async ValueTask<PublishedArtefact?> QueryAsync(WorkspaceId workspace, string sql, ArtefactKind kind, string name, string? version, CancellationToken ct)
    {
        try
        {
            await using var tx = await source.BeginForAsync(workspace, ct);
            await using var command = tx.Command(sql);
            command.Parameters.AddWithValue("w", workspace.Value);
            command.Parameters.AddWithValue("k", KindName(kind));
            command.Parameters.AddWithValue("n", name);
            if (version is not null)
            {
                command.Parameters.AddWithValue("v", version);
            }

            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return null;
            }

            var artefact = new PublishedArtefact(workspace, new ArtefactRef(kind, name, reader.GetString(0)))
            {
                Schema = reader.GetString(1),
                Content = reader.GetFieldValue<byte[]>(2),
                ContentHash = reader.GetString(3),
                DesignVersion = reader.IsDBNull(4) ? null : new DesignVersionId(reader.GetGuid(4)),
                ExpiresAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            };
            return await reader.ReadAsync(ct) ? null : artefact;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            throw new ArtefactStoreUnavailableException("The artefact store could not be reached.", exception);
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is SocketException or TimeoutException || (exception is NpgsqlException npgsql && npgsql is not PostgresException { SqlState: not ("57P01" or "57P02" or "57P03" or "53300") });
}
