namespace Prism.Studio.Stores.PostgreSql;

/// <summary>A secret's name in a workspace, with who made it; never its value.</summary>
public sealed record SecretName(string Name, string CreatedBy, DateTimeOffset CreatedAt)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }
}

/// <summary>The names of a workspace's secrets (T2.3; L02, section 5), under the workspace's row-level security. The values live in the host's
/// secret provider.</summary>
public sealed class PostgreSqlSecretNames(StudioDataSource source, TimeProvider time)
{
    /// <summary>Records a name; false when the workspace has it already.</summary>
    public async ValueTask<bool> AddAsync(WorkspaceId workspace, string name, string createdBy, string? description, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.secrets (workspace_id, name, description, created_by, created_at) VALUES (@w, @n, @d, @b, @t)
            ON CONFLICT (workspace_id, name) DO NOTHING
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("n", name);
        command.Parameters.AddWithValue("d", (object?)description ?? DBNull.Value);
        command.Parameters.AddWithValue("b", createdBy);
        command.Parameters.AddWithValue("t", time.GetUtcNow());
        var added = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    /// <summary>The workspace's names, in order.</summary>
    public async ValueTask<IReadOnlyList<SecretName>> ListAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT name, description, created_by, created_at FROM prism_studio.secrets WHERE workspace_id = @w ORDER BY name");
        command.Parameters.AddWithValue("w", workspace.Value);
        var names = new List<SecretName>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                names.Add(new SecretName(reader.GetString(0), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3)) { Description = reader.IsDBNull(1) ? null : reader.GetString(1) });
            }
        }

        await tx.CommitAsync(ct);
        return names;
    }
}
