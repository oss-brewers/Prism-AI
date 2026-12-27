using System.Text.Json;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Reading;

/// <summary>The catalogue as the resolver reads it (T6.4; L04, section 8): guardrail choices, sandbox profiles and prompts from their tables (T8.5),
/// credentials and secrets by name (T2.3). Tools, MCP servers and skills have no rows until T8.2 to T8.4: a document that names one does not resolve
/// until then. A catalogue item is the workspace's: any member may use it, a key or an embedded visitor may not.</summary>
public sealed class CatalogueReader(StudioDataSource source, IWorkspaceContext workspace) : ICatalogueReader
{
    /// <inheritdoc />
    public ValueTask<Lookup<ToolPlan>> FindToolAsync(string slug, CancellationToken ct) => ValueTask.FromResult(Member() ? Lookup.Missing<ToolPlan>() : Lookup.NotPermitted<ToolPlan>());

    /// <inheritdoc />
    public ValueTask<Lookup<McpServerEntry>> FindMcpServerAsync(string slug, CancellationToken ct) =>
        ValueTask.FromResult(Member() ? Lookup.Missing<McpServerEntry>() : Lookup.NotPermitted<McpServerEntry>());

    /// <inheritdoc />
    public ValueTask<Lookup<SkillEntry>> FindSkillAsync(string slug, int? version, CancellationToken ct) =>
        ValueTask.FromResult(Member() ? Lookup.Missing<SkillEntry>() : Lookup.NotPermitted<SkillEntry>());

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
