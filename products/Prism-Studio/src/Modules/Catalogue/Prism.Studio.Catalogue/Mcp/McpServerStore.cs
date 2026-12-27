using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Canvas;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Catalogue.Mcp;

/// <summary>A tool of an MCP server's list, as Studio keeps it: the server's name and description, the schema of its arguments, and the risk its
/// own annotations claim (<c>ReadOnly</c> when they claim none).</summary>
/// <param name="Name">The server's name for it.</param>
/// <param name="Risk">The risk its annotations claim.</param>
public sealed record McpListedTool(string Name, string Risk)
{
    /// <summary>The server's description.</summary>
    public string? Description { get; init; }

    /// <summary>The JSON Schema of its arguments.</summary>
    public JsonElement InputSchema { get; init; }
}

/// <summary>An MCP server as it is stored (L02, section 5; migrations 0019 and 0021).</summary>
internal sealed record McpServerRow(Guid Id, string Slug, string Name, string Url, IReadOnlyDictionary<string, string> Headers, string DefaultRisk,
    IReadOnlyDictionary<string, string> ToolRisks, IReadOnlyList<string>? AllowedTools, IReadOnlyList<McpListedTool> Tools, string? ToolsHash,
    IReadOnlyList<McpListedTool> AcceptedTools, string? AcceptedToolsHash, DateTimeOffset? RefreshedAt, DateTimeOffset? AcceptedAt, string? AcceptedBy,
    string? RefreshError, bool Enabled, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>Whether an administrator accepted a list: until then the server offers nothing.</summary>
    public bool Accepted => AcceptedToolsHash is not null;

    /// <summary>The accepted tools the registration offers: all of them, or those <see cref="AllowedTools"/> names.</summary>
    public IEnumerable<McpListedTool> Offered => AcceptedTools.Where(t => AllowedTools is null || AllowedTools.Contains(t.Name, StringComparer.Ordinal));

    /// <summary>The host of its address.</summary>
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var address) ? address.IdnHost : Url;

    /// <summary>A tool's risk: what its annotations claim, raised to the registration's risk for it, or to the server's default; never lowered,
    /// since the server is not trusted.</summary>
    public string RiskOf(McpListedTool tool) => McpRisks.Higher(tool.Risk, ToolRisks.TryGetValue(tool.Name, out var set) ? set : DefaultRisk);

    /// <summary>The registration's hash: the canonical form of its address, header secret names, risks and allowed tools, which the audit trail
    /// records before and after a change.</summary>
    public string RegistrationHash => Canonical.Hash(new JsonObject
    {
        ["url"] = Url,
        ["headers"] = JsonSerializer.SerializeToNode(Headers),
        ["defaultRisk"] = DefaultRisk,
        ["toolRisks"] = JsonSerializer.SerializeToNode(ToolRisks),
        ["allowedTools"] = AllowedTools is null ? null : JsonSerializer.SerializeToNode(AllowedTools),
    });

    /// <summary>The server as Prism-Agents' tenant settings hold it (L06, section 5). Prism-Agents classifies a server's tools by one default risk,
    /// raised by a tool's own annotations: the default it is given is the highest of the server's default and of every risk the registration sets
    /// for a tool, so that no tool runs at a lower risk than Studio shows.</summary>
    public AgentMcpServer Projection => new(Slug, new Uri(Url))
    {
        Headers = Headers,
        DefaultRisk = ToolRisks.Values.Aggregate(DefaultRisk, McpRisks.Higher),
        AllowedTools = AllowedTools,
        PinnedToolsHash = AcceptedToolsHash,
    };
}

/// <summary>The risk classes in order.</summary>
internal static class McpRisks
{
    /// <summary>The classes, lowest first.</summary>
    public static readonly string[] All = ["ReadOnly", "StateChanging", "Destructive"];

    /// <summary>The higher of two classes; an unknown one counts as the highest.</summary>
    public static string Higher(string a, string b) => Rank(a) >= Rank(b) ? a : b;

    private static int Rank(string risk) => Array.IndexOf(All, risk) is var i and >= 0 ? i : All.Length;
}

/// <summary>The rows of <c>prism_studio.mcp_servers</c> (T8.3).</summary>
public sealed class McpServerStore(StudioDataSource source)
{
    internal const string Columns = """
        id, slug, name, url, headers, default_risk, tool_risks, allowed_tools, tools, tools_hash, accepted_tools, accepted_tools_hash, refreshed_at,
        accepted_at, accepted_by, refresh_error, enabled, created_by, created_at, updated_at
        """;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Every server of the workspace, in slug order; or the one of a slug.</summary>
    internal async Task<IReadOnlyList<McpServerRow>> ReadAsync(WorkspaceId workspace, string? slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        return await ReadAsync(tx, slug, ct);
    }

    internal static async Task<IReadOnlyList<McpServerRow>> ReadAsync(StudioTransaction tx, string? slug, CancellationToken ct, bool forUpdate = false)
    {
        await using var read = tx.Command($"""
            SELECT {Columns} FROM prism_studio.mcp_servers WHERE workspace_id = prism_studio.current_workspace() AND (@slug IS NULL OR slug = @slug) ORDER BY slug
            {(forUpdate ? "FOR UPDATE" : string.Empty)}
            """);
        read.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = (object?)slug ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        var rows = new List<McpServerRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(Row(reader));
        }

        return rows;
    }

    private static McpServerRow Row(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(4), Json) ?? [], reader.GetString(5),
        JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(6), Json) ?? [], reader.IsDBNull(7) ? null : reader.GetFieldValue<string[]>(7),
        ToolsOf(reader.GetString(8)), reader.IsDBNull(9) ? null : reader.GetString(9), ToolsOf(reader.GetString(10)), reader.IsDBNull(11) ? null : reader.GetString(11),
        reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12), reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
        reader.IsDBNull(14) ? null : reader.GetString(14), reader.IsDBNull(15) ? null : reader.GetString(15), reader.GetBoolean(16), reader.GetString(17),
        reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19));

    internal static IReadOnlyList<McpListedTool> ToolsOf(string json) => JsonSerializer.Deserialize<List<McpListedTool>>(json, Json) ?? [];

    internal static NpgsqlParameter ToolsParameter(string name, IEnumerable<McpListedTool> tools) =>
        new(name, NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(tools.OrderBy(t => t.Name, StringComparer.Ordinal).ToList(), Json) };

    internal static NpgsqlParameter MapParameter(string name, IReadOnlyDictionary<string, string> map) =>
        new(name, NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(map, Json) };

    /// <summary>The workspaces' enabled servers, as (workspace, slug), across every workspace: read in a system scope by the hourly refresh.</summary>
    internal static async Task<IReadOnlyList<(WorkspaceId Workspace, string Slug)>> EnabledAsync(StudioTransaction tx, int limit, CancellationToken ct)
    {
        await using var read = tx.Command("""
            SELECT m.workspace_id, m.slug FROM prism_studio.mcp_servers m JOIN prism_studio.workspaces w ON w.id = m.workspace_id
             WHERE m.enabled AND w.state = 'active' ORDER BY m.refreshed_at NULLS FIRST, m.workspace_id, m.slug LIMIT @limit
            """);
        read.Parameters.AddWithValue("limit", limit);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var found = new List<(WorkspaceId, string)>();
        while (await reader.ReadAsync(ct))
        {
            found.Add((new WorkspaceId(reader.GetString(0)), reader.GetString(1)));
        }

        return found;
    }
}
