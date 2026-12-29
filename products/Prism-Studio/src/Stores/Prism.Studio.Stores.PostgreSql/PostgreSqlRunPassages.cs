using Prism.Studio.Planes;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The passages runs retrieved (T10.5), in <c>run_passages</c> under the workspace's row-level security.</summary>
public sealed class PostgreSqlRunPassages(StudioDataSource source, TimeProvider time) : IRunPassages
{
    /// <inheritdoc />
    public async ValueTask AddAsync(WorkspaceId workspace, RunId run, IReadOnlyList<RunPassage> passages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(passages);
        if (passages.Count == 0)
        {
            return;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.run_passages (workspace_id, run_id, number, binding, chunk, ref, created_at)
            SELECT @w, @r, p.number, p.binding, p.chunk, p.ref, @t FROM unnest(@numbers, @bindings, @chunks, @refs) AS p(number, binding, chunk, ref)
            ON CONFLICT (workspace_id, run_id, number) DO NOTHING
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("t", time.GetUtcNow());
        command.Parameters.AddWithValue("numbers", passages.Select(p => p.Number).ToArray());
        command.Parameters.AddWithValue("bindings", passages.Select(p => p.Binding).ToArray());
        command.Parameters.AddWithValue("chunks", passages.Select(p => p.Chunk).ToArray());
        command.Parameters.Add(new Npgsql.NpgsqlParameter("refs", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = passages.Select(p => (object?)p.Ref ?? DBNull.Value).ToArray() });
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RunPassage>> ListAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT number, binding, chunk, ref FROM prism_studio.run_passages WHERE workspace_id = @w AND run_id = @r ORDER BY number");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        var passages = new List<RunPassage>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                passages.Add(new RunPassage(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)) { Ref = reader.IsDBNull(3) ? null : reader.GetString(3) });
            }
        }

        await tx.CommitAsync(ct);
        return passages;
    }
}

/// <summary>The passages runs retrieved, in memory: for a runtime without Studio's store, and for tests.</summary>
public sealed class InMemoryRunPassages : IRunPassages
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Workspace, string Run), SortedDictionary<int, RunPassage>> _runs = new();

    /// <inheritdoc />
    public ValueTask AddAsync(WorkspaceId workspace, RunId run, IReadOnlyList<RunPassage> passages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(passages);
        var held = _runs.GetOrAdd((workspace.Value, run.Value), _ => []);
        lock (held)
        {
            foreach (var passage in passages)
            {
                held.TryAdd(passage.Number, passage);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunPassage>> ListAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        if (!_runs.TryGetValue((workspace.Value, run.Value), out var held))
        {
            return ValueTask.FromResult<IReadOnlyList<RunPassage>>([]);
        }

        lock (held)
        {
            return ValueTask.FromResult<IReadOnlyList<RunPassage>>([.. held.Values]);
        }
    }
}
