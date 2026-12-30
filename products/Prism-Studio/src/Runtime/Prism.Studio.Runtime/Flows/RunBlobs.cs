using NpgsqlTypes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Runtime.Flows;

/// <summary>The files of runs on Studio's schema (<c>run_blobs</c>, migration <c>0034_run_blobs</c>; L05, section 4.2), under the workspace's
/// row-level security: a value of a flow's state over 64 KiB and a document a node generated outlive the process, so that a run that resumes
/// on another instance, or after a restart, reads what it wrote. A file is a row by workspace, run and key, with its bytes in the row
/// (STU-PLT-2). The run is the one the key names (<see cref="RunOf"/>). Writing a key again replaces it, which is what a node repeated after a
/// recovery does with the same bytes. Retention and a person's erasure delete a run's files with its other records, and a workspace's
/// deletion deletes them with every row of the workspace.</summary>
public sealed class PostgreSqlRunBlobStore(StudioDataSource source, TimeProvider time) : IRunBlobStore
{
    /// <summary>The most bytes of one file: 64 MiB. The node pack hands a file over whole and reads it back whole, so a file is held in memory
    /// once on each side; a larger one is refused when it is written.</summary>
    public const int MaximumBytes = 64 * 1024 * 1024;

    /// <summary>The most characters of a key.</summary>
    public const int MaximumKeyLength = 1000;

    /// <summary>The code of a file larger than <see cref="MaximumBytes"/>.</summary>
    public const string TooLargeCode = "run.file_too_large";

    /// <summary>The run a key belongs to: the second part of <c>runs/&lt;run&gt;/…</c> (a value of the state) and of <c>files/&lt;run&gt;/…</c> (a
    /// generated document, under its effect's key); empty for a key of another form, whose file retention removes by its age alone.</summary>
    public static string RunOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = key.Split('/', 3);
        return parts.Length == 3 && parts[0] is "runs" or "files" && parts[1].Length is > 0 and <= 200 ? parts[1] : string.Empty;
    }

    /// <inheritdoc />
    public async ValueTask PutAsync(WorkspaceId workspace, string key, ReadOnlyMemory<byte> content, string mediaType, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        if (key.Length > MaximumKeyLength)
        {
            throw new ArgumentException($"The key of a run's file has at most {MaximumKeyLength} characters.", nameof(key));
        }

        if (content.Length > MaximumBytes)
        {
            throw new NodeFailedException(TooLargeCode, $"The file '{key}' is {content.Length} bytes; a run keeps a file of at most {MaximumBytes} bytes.");
        }

        await using var tx = await source.BeginForAsync(workspace, cancellationToken);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.run_blobs (workspace_id, run_id, key, media_type, size_bytes, content, created_at) VALUES (@w, @r, @k, @m, @s, @c, @t)
            ON CONFLICT (workspace_id, run_id, key) DO UPDATE SET media_type = EXCLUDED.media_type, size_bytes = EXCLUDED.size_bytes, content = EXCLUDED.content
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", RunOf(key));
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("m", mediaType.Length <= 200 ? mediaType : mediaType[..200]);
        command.Parameters.AddWithValue("s", (long)content.Length);

        // The bytes go to the server as they are given: no copy of the file is made here.
        command.Parameters.Add(new Npgsql.NpgsqlParameter<ReadOnlyMemory<byte>>("c", NpgsqlDbType.Bytea) { TypedValue = content });
        command.Parameters.AddWithValue("t", time.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await using var tx = await source.BeginForAsync(workspace, cancellationToken);
        await using var command = tx.Command("SELECT content FROM prism_studio.run_blobs WHERE workspace_id = @w AND run_id = @r AND key = @k");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", RunOf(key));
        command.Parameters.AddWithValue("k", key);
        return await command.ExecuteScalarAsync(cancellationToken) as byte[];
    }
}
