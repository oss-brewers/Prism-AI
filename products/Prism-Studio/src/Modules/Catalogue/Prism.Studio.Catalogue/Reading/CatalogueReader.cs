using System.Text.Json;
using Prism.Studio.Catalogue.Mcp;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Catalogue.Tools;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Reading;

/// <summary>The catalogue as the resolver reads it (T6.4; L04, section 8): tools (T8.2), MCP servers (T8.3), guardrail choices, sandbox profiles and
/// prompts from their tables (T8.5), credentials and secrets by name (T2.3). Skills have no rows until T8.4: a document that names one does not
/// resolve until then. A catalogue item is the workspace's: any member may use one shared with the workspace, or their own; a key or an embedded
/// visitor may not. A tool or an MCP server switched off is not permitted; an MCP server whose list was never accepted, or whose list last read
/// differs from the accepted one, answers its two hashes for the resolver to refuse (<c>studio.mcp.tools_changed</c>). As validation reads it
/// (<see cref="ICatalogueIndexReader"/>), it lists the tools and the MCP servers in full and the names of the credentials and secrets.</summary>
public sealed class CatalogueReader(StudioDataSource source, IWorkspaceContext workspace, ToolStore tools, McpServerStore? mcp = null, IPermissionService? permissions = null)
    : ICatalogueReader, ICatalogueIndexReader
{
    /// <inheritdoc />
    public async ValueTask<Lookup<ToolPlan>> FindToolAsync(string slug, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<ToolPlan>();
        }

        var principal = workspace.RequirePrincipal();
        var rows = await tools.ReadAsync(principal.Workspace, slug, ct);
        return (rows.Count > 0 ? rows[0] : null) switch
        {
            null => Lookup.Missing<ToolPlan>(),
            { Enabled: true } row when await CatalogueResources.SeesAsync(workspace, permissions, row, ct) => Lookup.Found(row.Plan),
            _ => Lookup.NotPermitted<ToolPlan>(),
        };
    }

    /// <inheritdoc />
    public async ValueTask<CatalogueListing> ListAsync(CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var rows = await tools.ReadAsync(principal.Workspace, null, ct);
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var read = tx.Command("""
                SELECT name, kind, 0 FROM prism_studio.secrets WHERE workspace_id = prism_studio.current_workspace()
                UNION ALL SELECT name, kind, 1 FROM prism_studio.tool_credentials WHERE workspace_id = prism_studio.current_workspace()
                ORDER BY 3
                """);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                secrets[reader.GetString(0)] = reader.GetString(1);
            }
        }

        var member = Member();
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (member && await CatalogueResources.SeesAsync(workspace, permissions, row, ct))
            {
                seen.Add(row.Id);
            }
        }

        var servers = mcp is null ? [] : await mcp.ReadAsync(principal.Workspace, null, ct);
        var kinds = new HashSet<string>(StringComparer.Ordinal) { "tool" };
        if (mcp is not null)
        {
            kinds.Add("mcp-server");
        }

        return new CatalogueListing
        {
            Kinds = kinds,
            Secrets = secrets,
            Items = [.. rows.Select(r => new CatalogueListingItem("tool", r.Slug)
            {
                Usable = r.Enabled && seen.Contains(r.Id),
                ModelNames = [r.Descriptor.Name],
                Risk = r.Descriptor.Risk,
                Host = HostOf(r),
                CredentialKind = r.CredentialKind,
                DefaultCredential = r.DefaultCredential,
                Hash = r.RegistrationHash,
            }), .. servers.Select(r => new CatalogueListingItem("mcp-server", r.Slug)
            {
                Usable = member && r.Enabled && r.Accepted,
                ModelNames = [.. r.Offered.Select(t => t.Name)],
                Risk = r.Offered.Select(r.RiskOf).DefaultIfEmpty(r.DefaultRisk).Aggregate(McpRisks.Higher),
                Host = r.Host,
                Hash = r.AcceptedToolsHash,
            })],
        };
    }

    private static string? HostOf(ToolRow row) =>
        row.SourceKind == "http" && row.Settings.TryGetProperty("url", out var url) && url.GetString() is { } text
        && Uri.TryCreate(System.Text.RegularExpressions.Regex.Replace(text, @"\{[^}]*\}", "x"), UriKind.Absolute, out var address)
            ? address.Host
            : null;

    /// <inheritdoc />
    public async ValueTask<Lookup<McpServerEntry>> FindMcpServerAsync(string slug, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<McpServerEntry>();
        }

        if (mcp is null || await mcp.ReadAsync(workspace.RequireWorkspace(), slug, ct) is not [var row])
        {
            return Lookup.Missing<McpServerEntry>();
        }

        if (!row.Enabled)
        {
            return Lookup.NotPermitted<McpServerEntry>();
        }

        // A server never accepted has no accepted hash, which no list's hash equals, nor the mark of a list never read: the resolver refuses it as
        // a list that moved. An accepted server's list was read, since only a list read is accepted.
        return Lookup.Found(new McpServerEntry(slug, row.AcceptedToolsHash ?? string.Empty, row.ToolsHash ?? "unread")
        {
            Tools = row.Offered.ToDictionary(t => t.Name, row.RiskOf, StringComparer.Ordinal),
        });
    }

    /// <inheritdoc />
    public async ValueTask<Lookup<SkillEntry>> FindSkillAsync(string slug, int? version, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<SkillEntry>();
        }

        // A skill at the version of that number, or at its latest (T8.4): its plan names it by its slug and pins the version's hash, with the
        // description of its front matter, which the runtime tells the model before it loads the skill.
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT v.version, v.has_scripts, v.front_matter->>'description', s.id FROM prism_studio.skills s
              JOIN prism_studio.skill_versions v ON v.skill_id = s.id AND (CASE WHEN @version IS NULL THEN v.version = s.latest_version ELSE v.number = @version END)
             WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("version", (object?)version ?? DBNull.Value);
        read.Parameters["version"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer;
        SkillEntry entry;
        Guid id;
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                return Lookup.Missing<SkillEntry>();
            }

            entry = new SkillEntry(new SkillPlan(slug, reader.GetString(0)) { Description = reader.IsDBNull(2) ? null : reader.GetString(2) }, reader.GetBoolean(1));
            id = reader.GetGuid(3);
        }

        // Its files, by content hash, for a context layer that sends the skill to Prism-RAG with its templates (T10.3).
        await using var files = tx.Command("SELECT path, blob_hash, role FROM prism_studio.skill_files WHERE skill_id = @id AND version = @v ORDER BY path");
        files.Parameters.AddWithValue("id", id);
        files.Parameters.AddWithValue("v", entry.Plan.Version);
        var list = new List<SkillFile>();
        await using (var reader = await files.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                list.Add(new SkillFile(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        return Lookup.Found(entry with { Files = list });
    }

    /// <inheritdoc />
    public async ValueTask<Lookup<PromptEntry>> FindPromptAsync(string slug, int? version, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<PromptEntry>();
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT v.number, v.text FROM prism_studio.prompts p JOIN prism_studio.prompt_versions v ON v.prompt_id = p.id AND v.number = coalesce(@version, p.latest_version)
             WHERE p.workspace_id = prism_studio.current_workspace() AND p.slug = @slug
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("version", (object?)version ?? DBNull.Value);
        read.Parameters["version"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer;
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Lookup.Found(new PromptEntry(slug, reader.GetInt32(0), reader.GetString(1))) : Lookup.Missing<PromptEntry>();
    }

    /// <inheritdoc />
    public async ValueTask<Lookup<GuardrailPlan>> FindGuardrailAsync(string slug, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<GuardrailPlan>();
        }

        var found = await GuardrailsAsync(slug, requiredOnly: false, ct);
        return found.Count == 1 ? Lookup.Found(found[0]) : Lookup.Missing<GuardrailPlan>();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<GuardrailPlan>> RequiredGuardrailsAsync(CancellationToken ct) => await GuardrailsAsync(slug: null, requiredOnly: true, ct);

    /// <inheritdoc />
    public async ValueTask<Lookup<SandboxPlan>> FindSandboxAsync(string slug, CancellationToken ct)
    {
        if (!Member())
        {
            return Lookup.NotPermitted<SandboxPlan>();
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT isolation, limits, allowed_destinations, registration_hash FROM prism_studio.sandbox_profiles
             WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug
            """);
        read.Parameters.AddWithValue("slug", slug);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return Lookup.Missing<SandboxPlan>();
        }

        var limits = JsonSerializer.Deserialize<SandboxLimits>(reader.GetString(1), PlanJson.Options) ?? new SandboxLimits();
        return Lookup.Found(new SandboxPlan(slug, reader.GetString(3))
        {
            Isolation = reader.GetString(0),
            Limits = JsonSerializer.SerializeToElement(limits, PlanJson.Options),
            AllowedDestinations = [.. reader.GetFieldValue<string[]>(2).Order(StringComparer.Ordinal)],
        });
    }

    /// <inheritdoc />
    public async ValueTask<bool> CredentialExistsAsync(string name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT EXISTS (SELECT 1 FROM prism_studio.tool_credentials WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
                OR EXISTS (SELECT 1 FROM prism_studio.secrets WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
            """);
        read.Parameters.AddWithValue("name", name);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    private bool Member() => workspace.Principal is not null && !workspace.IsKey && !workspace.IsEmbed;

    private async Task<IReadOnlyList<GuardrailPlan>> GuardrailsAsync(string? slug, bool requiredOnly, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT guardrail, stage, settings, on_finding, escalate_to, registration_hash FROM prism_studio.guardrail_choices
             WHERE workspace_id = prism_studio.current_workspace() AND (@slug IS NULL OR slug = @slug) AND (NOT @required OR required)
             ORDER BY slug
            """);
        read.Parameters.AddWithValue("slug", (object?)slug ?? DBNull.Value);
        read.Parameters["slug"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
        read.Parameters.AddWithValue("required", requiredOnly);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var plans = new List<GuardrailPlan>();
        while (await reader.ReadAsync(ct))
        {
            plans.Add(new GuardrailPlan(reader.GetString(0), reader.GetString(5), reader.GetString(1))
            {
                Settings = JsonElement.Parse(reader.GetString(2)),
                OnFinding = reader.GetString(3),
                EscalateTo = reader.GetFieldValue<string[]>(4),
            });
        }

        return plans;
    }
}
