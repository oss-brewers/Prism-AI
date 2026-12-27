using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Canvas;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Catalogue.Tools;

/// <summary>A tool as it is stored (L02, section 5).</summary>
internal sealed record ToolRow(Guid Id, string Slug, string Name, string Description, string SourceKind, JsonElement Settings, ToolDescriptorPlan Descriptor,
    string RegistrationHash, JsonElement? Origin, string? CredentialKind, string? DefaultCredential, bool Builtin, bool Enabled, string Sharing, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>The plan a publication pins.</summary>
    public ToolPlan Plan => new(Slug, RegistrationHash) { Source = new ToolSourcePlan(SourceKind) { Settings = Settings }, Descriptor = Descriptor, Credential = DefaultCredential };

    /// <summary>Whether a principal may use it: shared with the workspace, or its own.</summary>
    public bool SharedWith(string subject) => Sharing == "workspace" || CreatedBy == subject;
}

/// <summary>The rows of <c>prism_studio.tools</c> (T8.2), and the built-in tools seeded for each workspace: each source's ready-made tools become
/// rows that can be disabled and not edited, brought up to date when a newer Studio describes them differently.</summary>
public sealed class ToolStore(StudioDataSource source, IEnumerable<IToolSource> sources, TimeProvider time)
{
    internal const string Columns = """
        id, slug, name, description, source_kind, source_settings, descriptor, registration_hash, origin, credential_kind, default_credential, builtin, enabled,
        sharing_scope, created_by, created_at, updated_at
        """;

    private readonly ConcurrentDictionary<string, bool> _seeded = new(StringComparer.Ordinal);

    /// <summary>The sources, by kind.</summary>
    public IReadOnlyList<IToolSource> Sources { get; } = [.. sources];

    /// <summary>The registration hash: the canonical form of the source's kind, its settings and the descriptor (L02, section 5).</summary>
    public static string HashOf(string sourceKind, JsonElement settings, ToolDescriptorPlan descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return Canonical.Hash(new JsonObject
        {
            ["sourceKind"] = sourceKind,
            ["sourceSettings"] = JsonNode.Parse(settings.GetRawText()),
            ["descriptor"] = JsonSerializer.SerializeToNode(descriptor, PlanJson.Options),
        });
    }

    /// <summary>Seeds the built-in tools of a workspace once in this process.</summary>
    public async Task EnsureBuiltinsAsync(WorkspaceId workspace, CancellationToken ct)
    {
        if (_seeded.ContainsKey(workspace.Value))
        {
            return;
        }

        var builtins = Sources.SelectMany(s => s.BuiltIns.Select(b => (Source: s, Tool: b))).ToList();
        if (builtins.Count > 0)
        {
            await using var tx = await source.BeginForAsync(workspace, ct);
            foreach (var (tool, builtin) in builtins)
            {
                var hash = HashOf(tool.Kind, builtin.Settings, builtin.Descriptor);
                await using var seed = tx.Command("""
                    INSERT INTO prism_studio.tools (id, workspace_id, slug, name, description, source_kind, source_settings, descriptor, registration_hash, builtin,
                                                    created_by, created_at, updated_at)
                    VALUES (@id, @w, @slug, @name, @description, @kind, @settings, @descriptor, @hash, true, 'system', @now, @now)
                    ON CONFLICT (workspace_id, slug) DO UPDATE SET name = EXCLUDED.name, description = EXCLUDED.description, source_kind = EXCLUDED.source_kind,
                           source_settings = EXCLUDED.source_settings, descriptor = EXCLUDED.descriptor, registration_hash = EXCLUDED.registration_hash,
                           updated_at = EXCLUDED.updated_at
                     WHERE tools.builtin AND tools.registration_hash <> EXCLUDED.registration_hash
                    """);
                seed.Parameters.AddWithValue("id", Guid.CreateVersion7(time.GetUtcNow()));
                seed.Parameters.AddWithValue("w", workspace.Value);
                seed.Parameters.AddWithValue("slug", builtin.Slug);
                seed.Parameters.AddWithValue("name", builtin.Descriptor.Name);
                seed.Parameters.AddWithValue("description", builtin.Descriptor.Description);
                seed.Parameters.AddWithValue("kind", tool.Kind);
                seed.Parameters.Add(new NpgsqlParameter("settings", NpgsqlDbType.Jsonb) { Value = builtin.Settings.GetRawText() });
                seed.Parameters.Add(new NpgsqlParameter("descriptor", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(builtin.Descriptor, PlanJson.Options) });
                seed.Parameters.AddWithValue("hash", hash);
                seed.Parameters.AddWithValue("now", time.GetUtcNow());
                await seed.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        _seeded[workspace.Value] = true;
    }

    /// <summary>Every tool of the workspace, in slug order; or the one of a slug.</summary>
    internal async Task<IReadOnlyList<ToolRow>> ReadAsync(WorkspaceId workspace, string? slug, CancellationToken ct)
    {
        await EnsureBuiltinsAsync(workspace, ct);
        await using var tx = await source.BeginForAsync(workspace, ct);
        return await ReadAsync(tx, slug, ct);
    }

    internal static async Task<IReadOnlyList<ToolRow>> ReadAsync(StudioTransaction tx, string? slug, CancellationToken ct)
    {
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.tools WHERE workspace_id = prism_studio.current_workspace() AND (@slug IS NULL OR slug = @slug) ORDER BY slug");
        read.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = (object?)slug ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        var rows = new List<ToolRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(Row(reader));
        }

        return rows;
    }

    internal static ToolRow Row(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), JsonElement.Parse(reader.GetString(5)),
        JsonSerializer.Deserialize<ToolDescriptorPlan>(reader.GetString(6), PlanJson.Options)!, reader.GetString(7),
        reader.IsDBNull(8) ? null : JsonElement.Parse(reader.GetString(8)), reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.GetBoolean(11), reader.GetBoolean(12), reader.GetString(13), reader.GetString(14), reader.GetFieldValue<DateTimeOffset>(15), reader.GetFieldValue<DateTimeOffset>(16));
}
