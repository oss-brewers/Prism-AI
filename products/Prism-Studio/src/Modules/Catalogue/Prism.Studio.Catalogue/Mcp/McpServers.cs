using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Catalogue.Tools;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Mcp;

/// <summary>A tool of an MCP server as the catalogue shows it.</summary>
/// <param name="Name">The server's name for it.</param>
/// <param name="Risk">Its risk: what its annotations claim, raised to the registration's risk for it or the server's default.</param>
public sealed record McpToolView(string Name, string Risk)
{
    /// <summary>The server's description.</summary>
    public string? Description { get; init; }

    /// <summary>The JSON Schema of its arguments.</summary>
    public JsonElement InputSchema { get; init; }

    /// <summary>Whether the registration offers it: every accepted tool, or those its allowed tools name.</summary>
    public bool Offered { get; init; } = true;
}

/// <summary>A tool whose description, schema or risk differs from the accepted one.</summary>
/// <param name="Name">The server's name for it.</param>
/// <param name="Risk">Its risk in the list last read.</param>
public sealed record McpChangedToolView(string Name, string Risk)
{
    /// <summary>What changed: <c>description</c>, <c>schema</c>, <c>risk</c>.</summary>
    public IReadOnlyList<string> Changes { get; init; } = [];
}

/// <summary>What the list a server gave last differs by from the accepted one: until an administrator accepts it, no agent sees it.</summary>
/// <param name="Added">Tools the accepted list does not have.</param>
/// <param name="Removed">Tools of the accepted list the server no longer lists.</param>
/// <param name="Changed">Tools whose description, schema or risk changed.</param>
public sealed record McpDifferenceView(IReadOnlyList<McpToolView> Added, IReadOnlyList<string> Removed, IReadOnlyList<McpChangedToolView> Changed);

/// <summary>An MCP server of the catalogue (STU-CAT-4; L02, section 5).</summary>
public sealed record McpServerView(Guid Id, string Slug, string Name, string Url, string DefaultRisk, bool Enabled)
{
    /// <summary>The headers its requests carry, each by the name of the secret that holds its value; never a value.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The risks the registration sets for tools, by name, where they differ from the default.</summary>
    public IReadOnlyDictionary<string, string> ToolRisks { get; init; } = new Dictionary<string, string>();

    /// <summary>The tools offered, by the server's names; every accepted tool when null.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The accepted tools: what a published agent is offered while the server still lists them so.</summary>
    public IReadOnlyList<McpToolView> Tools { get; init; } = [];

    /// <summary>The hash of the list the server gave last.</summary>
    public string? ToolsHash { get; init; }

    /// <summary>The hash of the accepted list, which publications pin; null until a list is accepted.</summary>
    public string? AcceptedToolsHash { get; init; }

    /// <summary>The difference of the list last read from the accepted one; null when they are the same.</summary>
    public McpDifferenceView? Pending { get; init; }

    /// <summary>When the list was last read.</summary>
    public DateTimeOffset? RefreshedAt { get; init; }

    /// <summary>Why the last read failed; null when it succeeded.</summary>
    public string? RefreshError { get; init; }

    /// <summary>When a list was last accepted.</summary>
    public DateTimeOffset? AcceptedAt { get; init; }

    /// <summary>Who accepted it.</summary>
    public string? AcceptedBy { get; init; }

    /// <summary>Whether the workspace's policy allows its host (<c>CNV-603</c>).</summary>
    public bool Allowed { get; init; } = true;

    /// <summary>The rules of the policy it breaks.</summary>
    public IReadOnlyList<string> PolicyRules { get; init; } = [];

    /// <summary>Who registered it.</summary>
    public string CreatedBy { get; init; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>The body of <c>POST /mcp-servers</c> and <c>PUT /mcp-servers/{server}</c>; a <c>PUT</c> replaces the registration.</summary>
public sealed record McpServerBody
{
    /// <summary>The slug, which Prism-Agents offers the server's tools under (<c>&lt;slug&gt;__&lt;tool&gt;</c>): a lower-case letter, then lower-case
    /// letters, digits and single underscores, at most 32 characters. Made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>The name people read.</summary>
    public string? Name { get; init; }

    /// <summary>The server's address, over Streamable HTTP.</summary>
    public string? Url { get; init; }

    /// <summary>The headers its requests carry, each by the name of a secret or tool credential of the workspace.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>Header values to keep as secrets of the workspace, written to the secret store and never read back: each becomes the secret
    /// <c>mcp-&lt;slug&gt;-&lt;header&gt;</c>, which the header then names.</summary>
    public IReadOnlyDictionary<string, string>? HeaderValues { get; init; }

    /// <summary>The risk of a tool the registration does not classify: <c>ReadOnly</c>, <c>StateChanging</c> (the default) or <c>Destructive</c>.</summary>
    public string? DefaultRisk { get; init; }

    /// <summary>Risks by tool, where they differ from the default.</summary>
    public IReadOnlyDictionary<string, string>? ToolRisks { get; init; }

    /// <summary>The tools offered, by the server's names; every accepted tool when absent.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }
}

/// <summary>The body of <c>POST /mcp-servers/{server}:accept-tools</c>: what the administrator saw, so that a list that moved meanwhile is not
/// accepted unseen.</summary>
public sealed record McpAcceptBody
{
    /// <summary>The hash of the list shown; refused with <c>studio.mcp.tools_changed</c> when the list last read has another.</summary>
    public string? ToolsHash { get; init; }

    /// <summary>The tools shown; refused with <c>studio.mcp.tools_changed</c> when the list last read has one not among them.</summary>
    public IReadOnlyList<string>? Tools { get; init; }
}

/// <summary>A workspace's MCP servers (T8.3; STU-CAT-4, STU-CAT-10): registered at an address the outbound guard allows, with header values as
/// secrets; their tool lists read through Prism-Agents' MCP client (<see cref="IAgentPlane.ListMcpToolsAsync"/>) on demand and hourly, and shown as
/// a difference from the accepted list until an administrator accepts it. A publication pins the accepted hash, and Prism-Agents withholds a
/// server's tools from a run when the server lists anything else, so that a change of a server's tools is seen by a person before any agent sees
/// it. Every enabled, accepted server is projected into the tenant's settings in Prism-Agents. A member reads them; an administrator changes them.</summary>
public sealed partial class McpServerService(StudioDataSource source, McpServerStore store, IWorkspaceContext workspace, IPolicyReader policies,
    IProjectionNotifier projection, IEnumerable<IAgentPlane> agents, IEnumerable<ISecretWriter> writers, IStudioAuditor audit, TimeProvider time,
    IServiceProvider services)
{
    /// <summary>The longest refresh error kept.</summary>
    public const int MaxError = 2000;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,99}$")]
    private static partial Regex HeaderPattern();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex SecretPattern();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    /// <summary>Whether a slug is one Prism-Agents can offer tools under.</summary>
    public static bool IsSlug(string? slug) => slug is not null && SlugPattern().IsMatch(slug) && !slug.Contains("__", StringComparison.Ordinal) && !slug.EndsWith('_');

    /// <summary>The servers.</summary>
    public async Task<Result<Page<McpServerView>>> ListAsync(CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        var policy = await policies.GetEffectiveAsync(ct);
        return new Page<McpServerView>([.. (await store.ReadAsync(workspace.RequireWorkspace(), null, ct)).Select(r => View(r, policy))]);
    }

    /// <summary>A server.</summary>
    public async Task<Result<McpServerView>> GetAsync(string slug, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        return await FindAsync(slug, ct) is { } row ? View(row, await policies.GetEffectiveAsync(ct)) : NotFound();
    }

    /// <summary>Registers a server. It offers nothing until its list is read and accepted.</summary>
    public async Task<Result<McpServerView>> CreateAsync(McpServerBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var made = await RegistrationAsync(body?.Slug ?? Slugify(body?.Name), body, ct);
        if (!made.IsSuccess)
        {
            return made.Error;
        }

        var server = made.Value;
        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.mcp_servers (id, workspace_id, slug, name, url, headers, default_risk, tool_risks, allowed_tools, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @name, @url, @headers, @risk, @risks, @allowed, @by, @now, @now)
                ON CONFLICT (workspace_id, slug) DO NOTHING
                """);
            Bind(insert, server);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("by", principal.Subject);
            insert.Parameters.AddWithValue("now", now);
            if (await insert.ExecuteNonQueryAsync(ct) == 0)
            {
                return new Error("studio.validation", $"The workspace has an MCP server called '{server.Slug}'.", ErrorKind.Conflict)
                {
                    Fields = [new FieldError("slug", "taken", $"The workspace has an MCP server called '{server.Slug}'.")],
                };
            }

            await KeepSecretsAsync(tx, server, ct);
            await tx.CommitAsync(ct);
        }

        await WriteSecretsAsync(server, ct);
        var row = (await FindAsync(server.Slug, ct))!;
        await AuditAsync("studio.catalogue.changed", server.Slug, new() { ["after"] = row.RegistrationHash }, ct);
        return View(row, await policies.GetEffectiveAsync(ct));
    }

    /// <summary>Replaces a server's registration. The accepted list stays: a server at a new address that lists other tools has them withheld until
    /// they are accepted.</summary>
    public async Task<Result<McpServerView>> UpdateAsync(string slug, McpServerBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return NotFound();
        }

        var made = await RegistrationAsync(slug, body, ct);
        if (!made.IsSuccess)
        {
            return made.Error;
        }

        var server = made.Value;
        var ws = workspace.RequireWorkspace();
        var dropped = OwnSecrets(existing).Except(server.Headers.Values, StringComparer.Ordinal).ToList();
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using var update = tx.Command("""
                UPDATE prism_studio.mcp_servers SET name = @name, url = @url, headers = @headers, default_risk = @risk, tool_risks = @risks, allowed_tools = @allowed,
                       updated_at = @now
                 WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug
                """);
            Bind(update, server);
            update.Parameters.AddWithValue("now", time.GetUtcNow());
            await update.ExecuteNonQueryAsync(ct);
            await KeepSecretsAsync(tx, server, ct);
            await DropSecretsAsync(tx, dropped, ct);
            await tx.CommitAsync(ct);
        }

        await WriteSecretsAsync(server, ct);
        await EraseSecretsAsync(ws, dropped, ct);
        var row = (await FindAsync(slug, ct))!;
        await AuditAsync("studio.catalogue.changed", slug, new() { ["before"] = existing.RegistrationHash, ["after"] = row.RegistrationHash }, ct);
        await ProjectAsync(ws, existing.Accepted, ct);
        return View(row, await policies.GetEffectiveAsync(ct));
    }

    /// <summary>Switches a server on or off: one switched off is taken out of the tenant's settings, and a design that names it does not publish.</summary>
    public async Task<Result<McpServerView>> EnableAsync(string slug, bool enabled, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return NotFound();
        }

        var ws = workspace.RequireWorkspace();
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using var update = tx.Command("UPDATE prism_studio.mcp_servers SET enabled = @enabled, updated_at = @now WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
            update.Parameters.AddWithValue("enabled", enabled);
            update.Parameters.AddWithValue("now", time.GetUtcNow());
            update.Parameters.AddWithValue("slug", slug);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.catalogue.changed", slug, new() { ["before"] = existing.RegistrationHash, ["after"] = existing.RegistrationHash, ["enabled"] = enabled ? "true" : "false" }, ct);
        await ProjectAsync(ws, existing.Accepted, ct);
        return (await GetAsync(slug, ct)).Value;
    }

    /// <summary>Deletes a server: refused while a live version pins it (<c>studio.catalogue.in_use</c>, with the versions). The header secrets it made
    /// itself are deleted with it.</summary>
    public async Task<Result<bool>> DeleteAsync(string slug, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return NotFound();
        }

        var ws = workspace.RequireWorkspace();
        var own = OwnSecrets(existing);
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            var live = await ToolService.LiveVersionsAsync(tx, slug, ct, "mcpServers");
            if (live.Count > 0)
            {
                return StudioErrors.Create(StudioErrors.CatalogueInUse, $"Live versions use the MCP server '{slug}': {string.Join(", ", live)}.") with
                {
                    Details = new Dictionary<string, string> { ["mcpServer"] = slug, ["versions"] = string.Join(",", live) },
                };
            }

            await using var delete = tx.Command("DELETE FROM prism_studio.mcp_servers WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
            delete.Parameters.AddWithValue("slug", slug);
            await delete.ExecuteNonQueryAsync(ct);
            await DropSecretsAsync(tx, own, ct);
            await tx.CommitAsync(ct);
        }

        await EraseSecretsAsync(ws, own, ct);

        await AuditAsync("studio.catalogue.changed", slug, new() { ["before"] = existing.RegistrationHash }, ct);
        await ProjectAsync(ws, existing.Accepted, ct);
        return true;
    }

    /// <summary>Reads the server's list now and keeps it with its hash; a list that differs from the accepted one is shown as a difference and offered
    /// to no agent until it is accepted. An address the outbound guard refuses is refused here as at registration.</summary>
    public async Task<Result<McpServerView>> RefreshAsync(string slug, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var principal = workspace.RequirePrincipal();
        var refreshed = await RefreshAsync(principal, slug, ct);
        return refreshed.IsSuccess ? View(refreshed.Value, await policies.GetEffectiveAsync(ct)) : refreshed.Error;
    }

    /// <summary>Accepts the list last read: its hash becomes the one publications pin and Prism-Agents' tenant settings hold.</summary>
    public async Task<Result<McpServerView>> AcceptAsync(string slug, McpAcceptBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var principal = workspace.RequirePrincipal();
        McpServerRow before;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            if ((await McpServerStore.ReadAsync(tx, slug, ct, forUpdate: true)) is not [var row])
            {
                return NotFound();
            }

            before = row;
            if (row.ToolsHash is null)
            {
                return Invalid("toolsHash", $"The list of the MCP server '{slug}' has not been read: refresh it first.");
            }

            if (body?.ToolsHash is { } shown && !string.Equals(shown, row.ToolsHash, StringComparison.OrdinalIgnoreCase))
            {
                return ToolsChanged(slug, "The server's list changed since it was shown: look at it again before accepting it.");
            }

            if (body?.Tools is { } seen && row.Tools.FirstOrDefault(t => !seen.Contains(t.Name, StringComparer.Ordinal)) is { } unseen)
            {
                return ToolsChanged(slug, $"The server now lists '{unseen.Name}', which was not shown: look at the list again before accepting it.");
            }

            if (row.ToolsHash == row.AcceptedToolsHash)
            {
                return View(row, await policies.GetEffectiveAsync(ct));
            }

            await using var accept = tx.Command("""
                UPDATE prism_studio.mcp_servers SET accepted_tools = tools, accepted_tools_hash = tools_hash, accepted_at = @now, accepted_by = @by, updated_at = @now
                 WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug
                """);
            accept.Parameters.AddWithValue("now", time.GetUtcNow());
            accept.Parameters.AddWithValue("by", principal.Subject);
            accept.Parameters.AddWithValue("slug", slug);
            await accept.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var difference = Difference(before);
        var details = new Dictionary<string, string>
        {
            ["after"] = before.ToolsHash!,
            ["added"] = string.Join(",", difference.Added.Select(t => t.Name)),
            ["removed"] = string.Join(",", difference.Removed),
            ["changed"] = string.Join(",", difference.Changed.Select(t => t.Name)),
        };
        if (before.AcceptedToolsHash is { } previous)
        {
            details["before"] = previous;
        }

        await AuditAsync("studio.mcp.tools_accepted", slug, details, ct);
        await ProjectAsync(principal.Workspace, true, ct);
        return (await GetAsync(slug, ct)).Value;
    }

    /// <summary>Reads a server's list as a principal of its workspace, a person or the hourly job, and keeps it; never accepts it. A failure is kept
    /// on the row, and answered.</summary>
    internal async Task<Result<McpServerRow>> RefreshAsync(Principal by, string slug, CancellationToken ct)
    {
        var rows = await store.ReadAsync(by.Workspace, slug, ct);
        if (rows is not [var row])
        {
            return NotFound();
        }

        if (await GuardAsync(row.Url, ct) is { } blocked)
        {
            await KeepErrorAsync(by.Workspace, slug, blocked.Message, ct);
            return blocked;
        }

        if (agents.FirstOrDefault() is not { } plane)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no agent plane to read an MCP server's tools through.");
        }

        McpToolList listed;
        try
        {
            listed = await plane.ListMcpToolsAsync(by, row.Projection with { PinnedToolsHash = null }, ct);
        }
        catch (PlaneException failure)
        {
            await KeepErrorAsync(by.Workspace, slug, failure.Error.Message, ct);
            return failure.Error;
        }

        var tools = listed.Tools.Select(t => new McpListedTool(t.Name, McpRisks.All.Contains(t.Risk) ? t.Risk : "Destructive")
        {
            Description = t.Description,
            InputSchema = t.InputSchema.ValueKind == JsonValueKind.Undefined ? JsonElement.Parse("""{"type":"object"}""") : t.InputSchema,
        }).ToList();
        await using (var tx = await source.BeginForAsync(by.Workspace, ct))
        {
            await using var keep = tx.Command("""
                UPDATE prism_studio.mcp_servers SET tools = @tools, tools_hash = @hash, refreshed_at = @now, refresh_error = NULL
                 WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug
                """);
            keep.Parameters.Add(McpServerStore.ToolsParameter("tools", tools));
            keep.Parameters.AddWithValue("hash", listed.Hash);
            keep.Parameters.AddWithValue("now", time.GetUtcNow());
            keep.Parameters.AddWithValue("slug", slug);
            await keep.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return (await store.ReadAsync(by.Workspace, slug, ct))[0];
    }

    /// <summary>The difference of the list last read from the accepted one, by name: tools added, removed, and changed in description, schema or
    /// risk. A server never accepted has every tool added.</summary>
    internal static McpDifferenceView Difference(McpServerRow row)
    {
        var accepted = row.AcceptedTools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var read = row.Tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var added = row.Tools.Where(t => !accepted.ContainsKey(t.Name)).Select(t => ToolView(row, t)).ToList();
        var removed = row.AcceptedTools.Where(t => !read.ContainsKey(t.Name)).Select(t => t.Name).ToList();
        var changed = new List<McpChangedToolView>();
        foreach (var tool in row.Tools.Where(t => accepted.ContainsKey(t.Name)))
        {
            var was = accepted[tool.Name];
            var changes = new List<string>();
            if (!string.Equals(was.Description, tool.Description, StringComparison.Ordinal))
            {
                changes.Add("description");
            }

            if (!JsonElement.DeepEquals(was.InputSchema, tool.InputSchema))
            {
                changes.Add("schema");
            }

            if (!string.Equals(was.Risk, tool.Risk, StringComparison.Ordinal))
            {
                changes.Add("risk");
            }

            if (changes.Count > 0)
            {
                changed.Add(new McpChangedToolView(tool.Name, row.RiskOf(tool)) { Changes = changes });
            }
        }

        return new McpDifferenceView(added, removed, changed);
    }

    internal static McpServerView View(McpServerRow row, EffectivePolicy? policy)
    {
        var findings = policy is null ? [] : new PolicyJudge(policy).McpServer(row.Host);
        var offered = row.Offered.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        return new McpServerView(row.Id, row.Slug, row.Name, row.Url, row.DefaultRisk, row.Enabled)
        {
            Headers = row.Headers,
            ToolRisks = row.ToolRisks,
            AllowedTools = row.AllowedTools,
            Tools = [.. row.AcceptedTools.Select(t => ToolView(row, t) with { Offered = offered.Contains(t.Name) })],
            ToolsHash = row.ToolsHash,
            AcceptedToolsHash = row.AcceptedToolsHash,
            Pending = row.ToolsHash is not null && row.ToolsHash != row.AcceptedToolsHash ? Difference(row) : null,
            RefreshedAt = row.RefreshedAt,
            RefreshError = row.RefreshError,
            AcceptedAt = row.AcceptedAt,
            AcceptedBy = row.AcceptedBy,
            Allowed = findings.Count == 0,
            PolicyRules = [.. findings.Select(f => f.Code)],
            CreatedBy = row.CreatedBy,
            CreatedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt,
        };
    }

    private static McpToolView ToolView(McpServerRow row, McpListedTool tool) =>
        new(tool.Name, row.RiskOf(tool)) { Description = tool.Description, InputSchema = tool.InputSchema };

    private async Task<McpServerRow?> FindAsync(string slug, CancellationToken ct) => (await store.ReadAsync(workspace.RequireWorkspace(), slug, ct)) is [var row] ? row : null;

    private sealed record Registration(string Slug, string Name, string Url, IReadOnlyDictionary<string, string> Headers, IReadOnlyDictionary<string, string> Values,
        string DefaultRisk, IReadOnlyDictionary<string, string> ToolRisks, IReadOnlyList<string>? AllowedTools);

    private async Task<Result<Registration>> RegistrationAsync(string? slug, McpServerBody? body, CancellationToken ct)
    {
        if (!IsSlug(slug))
        {
            return Invalid("slug", "A slug is a lower-case letter, then lower-case letters, digits and single underscores, at most 32 characters, not ending with an underscore.");
        }

        var name = body?.Name?.Trim() is { Length: > 0 } given ? given : slug!;
        if (name.Length > 100)
        {
            return Invalid("name", "A server's name is at most 100 characters.");
        }

        if (body?.Url is not { Length: > 0 and <= 2000 } url || !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(address.UserInfo))
        {
            return Invalid("url", "An MCP server is reached over Streamable HTTP at an absolute http or https address without credentials in it, at most 2,000 characters.");
        }

        if (await GuardAsync(address.AbsoluteUri, ct) is { } blocked)
        {
            return blocked;
        }

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (header, secret) in body.Headers ?? new Dictionary<string, string>())
        {
            if (!HeaderPattern().IsMatch(header))
            {
                return Invalid($"headers.{header}", "A header's name is letters, digits and hyphens, at most 100 characters.");
            }

            if (!SecretPattern().IsMatch(secret ?? string.Empty) || !await SecretExistsAsync(secret!, ct))
            {
                return Invalid($"headers.{header}", $"A header names a secret or tool credential of the workspace, never a value: there is none called '{secret}'.");
            }

            headers[header] = secret!;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (header, value) in body.HeaderValues ?? new Dictionary<string, string>())
        {
            if (!HeaderPattern().IsMatch(header))
            {
                return Invalid($"headerValues.{header}", "A header's name is letters, digits and hyphens, at most 100 characters.");
            }

            if (value is not { Length: > 0 and <= ToolCredentialService.MaxValueLength })
            {
                return Invalid($"headerValues.{header}", $"A header's value is 1 to {ToolCredentialService.MaxValueLength} characters.");
            }

            var secret = SecretPrefix(slug!) + NotSlug().Replace(header.ToLowerInvariant(), "-").Trim('-');
            secret = secret[..Math.Min(63, secret.Length)].TrimEnd('-');
            headers[header] = secret;
            values[secret] = value;
        }

        if (headers.Count > 20)
        {
            return Invalid("headers", "A server's requests carry at most 20 headers.");
        }

        if (values.Count > 0 && writers.All(w => !w.CanWrite))
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "The host's secret provider cannot be written by Studio: the operator fills it, and the header names the secret.");
        }

        var risk = body.DefaultRisk ?? "StateChanging";
        if (!McpRisks.All.Contains(risk))
        {
            return Invalid("defaultRisk", "A risk is ReadOnly, StateChanging or Destructive.");
        }

        var toolRisks = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (tool, toolRisk) in body.ToolRisks ?? new Dictionary<string, string>())
        {
            if (tool.Length is 0 or > 200 || !McpRisks.All.Contains(toolRisk))
            {
                return Invalid($"toolRisks.{tool}", "A tool's risk names the tool, at most 200 characters, and is ReadOnly, StateChanging or Destructive.");
            }

            toolRisks[tool] = toolRisk;
        }

        if (toolRisks.Count > 500 || body.AllowedTools is { Count: > 500 } || body.AllowedTools?.Any(t => t is not { Length: > 0 and <= 200 }) == true)
        {
            return Invalid("allowedTools", "At most 500 tools are named, each at most 200 characters.");
        }

        return new Registration(slug!, name, address.AbsoluteUri, headers, values, risk, toolRisks,
            body.AllowedTools is null ? null : [.. body.AllowedTools.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    private static string SecretPrefix(string slug) => "mcp-" + slug.Replace('_', '-') + "-";

    // The header secrets a server made itself from header values: those its headers name under its own prefix.
    private static List<string> OwnSecrets(McpServerRow row) =>
        [.. row.Headers.Values.Where(s => s.StartsWith(SecretPrefix(row.Slug), StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];

    private static async Task DropSecretsAsync(StudioTransaction tx, List<string> secrets, CancellationToken ct)
    {
        if (secrets.Count == 0)
        {
            return;
        }

        await using var delete = tx.Command("DELETE FROM prism_studio.secrets WHERE workspace_id = prism_studio.current_workspace() AND name = ANY(@names)");
        delete.Parameters.AddWithValue("names", secrets.ToArray());
        await delete.ExecuteNonQueryAsync(ct);
    }

    private async Task EraseSecretsAsync(WorkspaceId ws, List<string> secrets, CancellationToken ct)
    {
        if (writers.FirstOrDefault(w => w.CanWrite) is not { } writer)
        {
            return;
        }

        foreach (var secret in secrets)
        {
            await writer.DeleteAsync(ws, secret, ct);
            await AuditAsync("studio.secret.deleted", secret, new() { ["name"] = secret }, ct, "secret");
        }
    }

    // The outbound guard at registration and before each read (design 07, section 5): an address that resolves only to private ones is refused
    // unless the operator allowed its host. A host that does not resolve now is left to the guard of the call itself.
    private async Task<Error?> GuardAsync(string url, CancellationToken ct)
    {
        var host = new Uri(url).IdnHost;
        var guard = services.GetService<OutboundGuard>()
                    ?? new OutboundGuard(services.GetService<GuardedHttpClientFactory>()?.Options ?? services.GetService<OutboundHttpOptions>() ?? new OutboundHttpOptions());
        try
        {
            await guard.CheckAsync(host, ct);
            return null;
        }
        catch (OutboundBlockedException blocked)
        {
            return Invalid("url", blocked.Message);
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static void Bind(NpgsqlCommand command, Registration server)
    {
        command.Parameters.AddWithValue("slug", server.Slug);
        command.Parameters.AddWithValue("name", server.Name);
        command.Parameters.AddWithValue("url", server.Url);
        command.Parameters.Add(McpServerStore.MapParameter("headers", server.Headers));
        command.Parameters.AddWithValue("risk", server.DefaultRisk);
        command.Parameters.Add(McpServerStore.MapParameter("risks", server.ToolRisks));
        command.Parameters.Add(new NpgsqlParameter("allowed", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)server.AllowedTools?.ToArray() ?? DBNull.Value });
    }

    // The secrets a body's header values become: their rows here, in the registration's transaction; their values after it commits.
    private async Task KeepSecretsAsync(StudioTransaction tx, Registration server, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        foreach (var secret in server.Values.Keys)
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.secrets (workspace_id, name, description, kind, created_by, created_at, updated_at) VALUES (@w, @n, @d, 'token', @by, @now, @now)
                ON CONFLICT (workspace_id, name) DO UPDATE SET version = secrets.version + 1, updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("n", secret);
            upsert.Parameters.AddWithValue("d", $"A header of the MCP server {server.Slug}.");
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", time.GetUtcNow());
            await upsert.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task WriteSecretsAsync(Registration server, CancellationToken ct)
    {
        if (server.Values.Count == 0)
        {
            return;
        }

        var writer = writers.First(w => w.CanWrite);
        foreach (var (secret, value) in server.Values)
        {
            await writer.WriteAsync(workspace.RequireWorkspace(), secret, value, ct);
        }

        foreach (var secret in server.Values.Keys)
        {
            await AuditAsync("studio.secret.set", secret, new() { ["name"] = secret, ["mcpServer"] = server.Slug }, ct, "secret");
        }
    }

    private async Task<bool> SecretExistsAsync(string name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT EXISTS (SELECT 1 FROM prism_studio.tool_credentials WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
                OR EXISTS (SELECT 1 FROM prism_studio.secrets WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
            """);
        read.Parameters.AddWithValue("name", name);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    private async Task KeepErrorAsync(WorkspaceId ws, string slug, string message, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(ws, ct);
        await using var keep = tx.Command("UPDATE prism_studio.mcp_servers SET refresh_error = @error WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
        keep.Parameters.AddWithValue("error", message[..Math.Min(MaxError, message.Length)]);
        keep.Parameters.AddWithValue("slug", slug);
        await keep.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    // What Prism-Agents' tenant settings hold changes only for a server that was accepted (L06, section 5).
    private async Task ProjectAsync(WorkspaceId ws, bool accepted, CancellationToken ct)
    {
        if (accepted)
        {
            await projection.ChangedAsync(ws, ["agents"], ct);
        }
    }

    private async Task AuditAsync(string action, string target, Dictionary<string, string> details, CancellationToken ct, string kind = "mcp_server")
    {
        var principal = workspace.RequirePrincipal();
        var (actor, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actor, id, action, kind, target, "success", time.GetUtcNow())
        {
            Details = details,
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    private static string? Slugify(string? name)
    {
        if (name is null || NotSlug().Replace(name.Trim().ToLowerInvariant(), "_").Trim('_') is not { Length: > 0 } s)
        {
            return null;
        }

        s = char.IsAsciiLetter(s[0]) ? s : "m_" + s;
        return s[..Math.Min(32, s.Length)].TrimEnd('_');
    }

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's MCP servers.")
        : null;

    private Error? Administrator() => Member() ?? (!workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes the workspace's MCP servers.")
        : null);

    private static Error ToolsChanged(string slug, string message) => StudioErrors.Create(StudioErrors.McpToolsChanged, message) with
    {
        Details = new Dictionary<string, string> { ["mcpServer"] = slug },
    };

    private static Error NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such MCP server.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The routes of MCP servers (design 08, section 2.3).</summary>
public sealed class McpServerEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var servers = endpoints.MapWorkspaceGroup("mcp-servers", "Catalogue");
        servers.MapGet("/", async (McpServerService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListMcpServers").WithSummary("The workspace's MCP servers, each with its accepted tools and what its last list differs by.").Produces<Page<McpServerView>>();
        servers.MapPost("/", async (McpServerService service, [FromBody] McpServerBody? body, CancellationToken ct) => Created(await service.CreateAsync(body, ct)))
            .WithName("CreateMcpServer").WithSummary("Registers an MCP server at an address the outbound guard allows; it offers nothing until its tools are accepted.")
            .Produces<McpServerView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        servers.MapGet("/{server}", async (McpServerService service, string server, CancellationToken ct) => (await service.GetAsync(server, ct)).ToHttpResult())
            .WithName("GetMcpServer").WithSummary("An MCP server.").Produces<McpServerView>().ProducesProblem(StatusCodes.Status404NotFound);
        servers.MapPut("/{server}", async (McpServerService service, string server, [FromBody] McpServerBody? body, CancellationToken ct) => (await service.UpdateAsync(server, body, ct)).ToHttpResult())
            .WithName("UpdateMcpServer").WithSummary("Replaces an MCP server's registration; its accepted tools stay accepted.")
            .Produces<McpServerView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        servers.MapDelete("/{server}", async (McpServerService service, string server, CancellationToken ct) => NoContent(await service.DeleteAsync(server, ct)))
            .WithName("DeleteMcpServer").WithSummary("Deletes an MCP server that no live version pins.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        servers.MapPost("/{server}:enable", async (McpServerService service, string server, CancellationToken ct) => (await service.EnableAsync(server, true, ct)).ToHttpResult())
            .WithName("EnableMcpServer").WithSummary("Switches an MCP server on.").Produces<McpServerView>().ProducesProblem(StatusCodes.Status404NotFound);
        servers.MapPost("/{server}:disable", async (McpServerService service, string server, CancellationToken ct) => (await service.EnableAsync(server, false, ct)).ToHttpResult())
            .WithName("DisableMcpServer").WithSummary("Switches an MCP server off: it leaves the tenant's settings, and a design that names it does not publish.")
            .Produces<McpServerView>().ProducesProblem(StatusCodes.Status404NotFound);
        servers.MapPost("/{server}:refresh", async (McpServerService service, string server, CancellationToken ct) => (await service.RefreshAsync(server, ct)).ToHttpResult())
            .WithName("RefreshMcpServer").WithSummary("Reads the server's tools now through Prism-Agents' MCP client; a list that differs from the accepted one is shown as a difference.")
            .Produces<McpServerView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        servers.MapPost("/{server}:accept-tools", async (McpServerService service, string server, [FromBody] McpAcceptBody? body, CancellationToken ct) => (await service.AcceptAsync(server, body, ct)).ToHttpResult())
            .WithName("AcceptMcpServerTools").WithSummary("Accepts the list last read: its hash is what publications pin and Prism-Agents holds.")
            .Produces<McpServerView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static IResult Created<T>(Result<T> result) => result.IsSuccess ? Results.Json(result.Value, statusCode: StatusCodes.Status201Created) : result.Error!.ToProblem();

    private static IResult NoContent(Result<bool> result) => result.IsSuccess ? Results.NoContent() : result.Error!.ToProblem();
}
