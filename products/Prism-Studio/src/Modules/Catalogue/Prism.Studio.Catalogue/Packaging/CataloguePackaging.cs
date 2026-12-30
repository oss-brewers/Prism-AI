using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.Catalogue.Guardrails;
using Prism.Studio.Catalogue.Prompts;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Catalogue.Skills;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Packaging;

/// <summary>The catalogue's part of a package (T12.1; design 04, section 10). Tools and MCP servers are copied as they are registered, their
/// source settings, descriptors and accepted tool lists included, so that their registration hashes are the same in the target; skills are imported
/// from the files of their latest version, prompts from the text of theirs, and guardrail choices and sandbox profiles through their own services.
/// A definition names the credentials and secrets an item reads and never holds a value: a tool's credential is a name, an MCP server's header is the
/// name of the secret that holds its value. Built-in tools are not exported: every workspace has them.</summary>
public sealed class CataloguePackaging(StudioDataSource source, IWorkspaceContext workspace, IEnumerable<IToolSource> toolSources, IEnumerable<IGuardrailFactory> guardrails,
    SkillService skills, PromptService prompts, GuardrailChoiceService choices, SandboxProfileService sandboxes, IStudioAuditor audit, TimeProvider time) : ICataloguePackaging
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public IReadOnlySet<string> ToolSources() => toolSources.Select(s => s.Kind).ToFrozenSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public IReadOnlySet<string> Guardrails() => guardrails.Select(g => g.Id).ToFrozenSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<CataloguePackageItem>> ExportAsync(IReadOnlyCollection<(string Kind, string Slug)>? only, CancellationToken ct)
    {
        bool Wanted(string kind, string slug) => only is null || only.Contains((kind, slug));
        var items = new List<CataloguePackageItem>();
        var ws = workspace.RequireWorkspace();
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using (var read = tx.Command("""
                SELECT slug, name, description, source_kind, source_settings, descriptor, registration_hash, origin, credential_kind, default_credential, enabled, sharing_scope
                  FROM prism_studio.tools WHERE workspace_id = prism_studio.current_workspace() AND NOT builtin ORDER BY slug
                """))
            await using (var reader = await read.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var slug = reader.GetString(0);
                    if (!Wanted("tool", slug))
                    {
                        continue;
                    }

                    var credential = reader.IsDBNull(9) ? null : reader.GetString(9);
                    var definition = new JsonObject
                    {
                        ["name"] = reader.GetString(1),
                        ["description"] = reader.GetString(2),
                        ["sourceKind"] = reader.GetString(3),
                        ["settings"] = JsonNode.Parse(reader.GetString(4)),
                        ["descriptor"] = JsonNode.Parse(reader.GetString(5)),
                        ["registrationHash"] = reader.GetString(6),
                        ["origin"] = reader.IsDBNull(7) ? null : JsonNode.Parse(reader.GetString(7)),
                        ["credentialKind"] = reader.IsDBNull(8) ? null : reader.GetString(8),
                        ["defaultCredential"] = credential,
                        ["enabled"] = reader.GetBoolean(10),
                        ["sharing"] = reader.GetString(11),
                    };
                    items.Add(new CataloguePackageItem("tool", slug, Element(definition)) { ToolSource = reader.GetString(3), Credentials = credential is null ? [] : [credential] });
                }
            }

            await using (var read = tx.Command("""
                SELECT slug, name, url, headers, default_risk, tool_risks, allowed_tools, tools, tools_hash, accepted_tools, accepted_tools_hash, enabled
                  FROM prism_studio.mcp_servers WHERE workspace_id = prism_studio.current_workspace() ORDER BY slug
                """))
            await using (var reader = await read.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var slug = reader.GetString(0);
                    if (!Wanted("mcp-server", slug))
                    {
                        continue;
                    }

                    var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3)) ?? [];
                    var definition = new JsonObject
                    {
                        ["name"] = reader.GetString(1),
                        ["url"] = reader.GetString(2),
                        ["headers"] = JsonSerializer.SerializeToNode(headers),
                        ["defaultRisk"] = reader.GetString(4),
                        ["toolRisks"] = JsonNode.Parse(reader.GetString(5)),
                        ["allowedTools"] = reader.IsDBNull(6) ? null : JsonSerializer.SerializeToNode(reader.GetFieldValue<string[]>(6)),
                        ["tools"] = JsonNode.Parse(reader.GetString(7)),
                        ["toolsHash"] = reader.IsDBNull(8) ? null : reader.GetString(8),
                        ["acceptedTools"] = JsonNode.Parse(reader.GetString(9)),
                        ["acceptedToolsHash"] = reader.IsDBNull(10) ? null : reader.GetString(10),
                        ["enabled"] = reader.GetBoolean(11),
                    };
                    items.Add(new CataloguePackageItem("mcp-server", slug, Element(definition)) { Credentials = [.. headers.Values.Distinct(StringComparer.Ordinal)] });
                }
            }

            await using (var read = tx.Command("""
                SELECT p.slug, p.name, p.description, v.text, v.variables
                  FROM prism_studio.prompts p JOIN prism_studio.prompt_versions v ON v.prompt_id = p.id AND v.number = p.latest_version
                 WHERE p.workspace_id = prism_studio.current_workspace() ORDER BY p.slug
                """))
            await using (var reader = await read.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var slug = reader.GetString(0);
                    if (Wanted("prompt", slug))
                    {
                        items.Add(new CataloguePackageItem("prompt", slug, Element(new JsonObject
                        {
                            ["name"] = reader.GetString(1),
                            ["description"] = reader.IsDBNull(2) ? null : reader.GetString(2),
                            ["text"] = reader.GetString(3),
                            ["variables"] = JsonSerializer.SerializeToNode(reader.GetFieldValue<string[]>(4)),
                        })));
                    }
                }
            }
        }

        foreach (var choice in await choices.ReadAsync(ws, ct))
        {
            if (Wanted("guardrail", choice.Slug))
            {
                items.Add(new CataloguePackageItem("guardrail", choice.Slug, Element(new JsonObject
                {
                    ["guardrail"] = choice.Guardrail,
                    ["stage"] = choice.Stage,
                    ["settings"] = JsonNode.Parse(choice.Settings.GetRawText()),
                    ["onFinding"] = choice.OnFinding,
                    ["escalateTo"] = JsonSerializer.SerializeToNode(choice.EscalateTo),
                    ["required"] = choice.Required,
                    ["registrationHash"] = choice.RegistrationHash,
                }))
                { Guardrail = choice.Guardrail });
            }
        }

        if (await sandboxes.ListAsync(ct) is { IsSuccess: true } profiles)
        {
            foreach (var profile in profiles.Value.Where(p => Wanted("sandbox", p.Slug)))
            {
                items.Add(new CataloguePackageItem("sandbox", profile.Slug, JsonSerializer.SerializeToElement(new SandboxProfileBody
                {
                    Isolation = profile.Isolation,
                    Limits = profile.Limits,
                    AllowedDestinations = profile.AllowedDestinations,
                    IdleLimitSeconds = profile.IdleLimitSeconds,
                }, Web)));
            }
        }

        if (await skills.ListAsync(ct) is { IsSuccess: true } listed)
        {
            foreach (var skill in listed.Value.Items.Where(s => s.LatestVersion > 0 && Wanted("skill", s.Slug)))
            {
                var files = new List<CataloguePackageFile>();
                if (await skills.GetVersionAsync(skill.Slug, skill.LatestVersion, ct) is { IsSuccess: true } version)
                {
                    foreach (var path in version.Value.Files)
                    {
                        if (await skills.ReadFileAsync(skill.Slug, skill.LatestVersion, path, ct) is { IsSuccess: true } file)
                        {
                            files.Add(new CataloguePackageFile(path, file.Value.Content));
                        }
                    }
                }

                items.Add(new CataloguePackageItem("skill", skill.Slug, Element(new JsonObject { ["description"] = skill.Description, ["version"] = skill.Version })) { Files = files });
            }
        }

        return items;
    }

    private static readonly string[] Kinds = ["tool", "mcp-server", "prompt", "guardrail", "sandbox", "skill"];

    /// <inheritdoc />
    public async ValueTask<Error?> CheckAsync(IReadOnlyList<CataloguePackageItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var existing = await ExistingAsync(ct);
        var fresh = items.Where(i => !existing.Contains($"{i.Kind}:{i.Slug}")).ToList();
        if (fresh.FirstOrDefault(i => !Kinds.Contains(i.Kind)) is { } unknown)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, $"The package holds a catalogue item of a kind this deployment does not know: '{unknown.Kind}'.");
        }

        return fresh.Count > 0 && (workspace.Principal is null || workspace.IsKey || workspace.IsEmbed || !workspace.Holds(Permission.ManageCatalogue))
            ? StudioErrors.Create(StudioErrors.AuthForbidden, $"The package brings catalogue items this workspace does not have ({string.Join(", ", fresh.Select(f => $"{f.Kind} '{f.Slug}'"))}): only an administrator or the owner adds them.")
            : null;
    }

    /// <inheritdoc />
    public async ValueTask<Result<CatalogueImportOutcome>> ImportAsync(IReadOnlyList<CataloguePackageItem> items, IReadOnlyDictionary<string, string> credentials, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(credentials);
        var created = new List<string>();
        var kept = new List<string>();
        var existing = await ExistingAsync(ct);
        string Map(string name) => credentials.TryGetValue(name, out var mapped) ? mapped : name;
        var fresh = items.Where(i => !existing.Contains($"{i.Kind}:{i.Slug}")).ToList();
        kept.AddRange(items.Where(i => existing.Contains($"{i.Kind}:{i.Slug}")).Select(i => $"{i.Kind}:{i.Slug}"));
        if (fresh.Count > 0 && (workspace.Principal is null || workspace.IsKey || workspace.IsEmbed || !workspace.Holds(Permission.ManageCatalogue)))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, $"The package brings catalogue items this workspace does not have ({string.Join(", ", fresh.Select(f => $"{f.Kind} '{f.Slug}'"))}): only an administrator or the owner adds them.");
        }

        var principal = workspace.RequirePrincipal();
        var by = principal.Subject;
        foreach (var item in fresh)
        {
            var definition = item.Definition;
            Error? failure = null;
            switch (item.Kind)
            {
                case "tool":
                    await InsertToolAsync(item.Slug, definition, by, Map, ct);
                    break;
                case "mcp-server":
                    await InsertMcpServerAsync(item.Slug, definition, by, Map, ct);
                    break;
                case "prompt":
                    var prompt = await prompts.AddVersionAsync(item.Slug, new PromptVersionBody
                    {
                        Name = Text(definition, "name"),
                        Description = Text(definition, "description"),
                        Text = Text(definition, "text"),
                        Variables = definition.TryGetProperty("variables", out var variables) ? variables.Deserialize<string[]>(Web) : null,
                    }, ct);
                    failure = prompt.IsSuccess ? null : prompt.Error;
                    break;
                case "guardrail":
                    var choice = await choices.PutAsync(item.Slug, new GuardrailChoiceBody
                    {
                        Guardrail = Text(definition, "guardrail"),
                        Stage = Text(definition, "stage"),
                        Settings = definition.TryGetProperty("settings", out var settings) ? settings.Clone() : null,
                        OnFinding = Text(definition, "onFinding"),
                        EscalateTo = definition.TryGetProperty("escalateTo", out var escalate) ? escalate.Deserialize<string[]>(Web) : null,
                        Required = definition.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
                    }, ct);
                    failure = choice.IsSuccess ? null : choice.Error;
                    break;
                case "sandbox":
                    var profile = await sandboxes.PutAsync(item.Slug, definition.Deserialize<SandboxProfileBody>(Web), ct);
                    failure = profile.IsSuccess ? null : profile.Error;
                    break;
                case "skill":
                    var skill = await skills.ImportAsync([.. item.Files.Select(f => new SkillUploadFile(f.Path, f.Content))], ct);
                    failure = skill.IsSuccess ? null : skill.Error;
                    break;
                default:
                    failure = StudioErrors.Create(StudioErrors.DesignUnreadable, $"The package holds a catalogue item of a kind this deployment does not know: '{item.Kind}'.");
                    break;
            }

            if (failure is not null)
            {
                // The items before it were written by their own services and stay: the refusal names them.
                return failure with
                {
                    Message = $"The {item.Kind} '{item.Slug}' could not be added: {failure.Message}",
                    Details = new Dictionary<string, string>(failure.Details) { ["created"] = string.Join(",", created) },
                };
            }

            created.Add($"{item.Kind}:{item.Slug}");
        }

        return new CatalogueImportOutcome(created, kept);
    }

    private async Task<HashSet<string>> ExistingAsync(CancellationToken ct)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT 'tool:' || slug FROM prism_studio.tools WHERE workspace_id = prism_studio.current_workspace()
            UNION ALL SELECT 'mcp-server:' || slug FROM prism_studio.mcp_servers WHERE workspace_id = prism_studio.current_workspace()
            UNION ALL SELECT 'prompt:' || slug FROM prism_studio.prompts WHERE workspace_id = prism_studio.current_workspace()
            UNION ALL SELECT 'guardrail:' || slug FROM prism_studio.guardrail_choices WHERE workspace_id = prism_studio.current_workspace()
            UNION ALL SELECT 'sandbox:' || slug FROM prism_studio.sandbox_profiles WHERE workspace_id = prism_studio.current_workspace()
            UNION ALL SELECT 'skill:' || slug FROM prism_studio.skills WHERE workspace_id = prism_studio.current_workspace()
            """);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetString(0));
        }

        return found;
    }

    private async Task InsertToolAsync(string slug, JsonElement d, string by, Func<string, string> map, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.tools (id, workspace_id, slug, name, description, source_kind, source_settings, descriptor, registration_hash, origin,
                    credential_kind, default_credential, builtin, enabled, sharing_scope, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @name, @description, @kind, @settings, @descriptor, @hash, @origin, @credentialKind, @credential, false, @enabled, @sharing, @by, @now, @now)
                """);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("slug", slug);
            insert.Parameters.AddWithValue("name", Text(d, "name") ?? slug);
            insert.Parameters.AddWithValue("description", Text(d, "description") ?? string.Empty);
            insert.Parameters.AddWithValue("kind", Text(d, "sourceKind") ?? "http");
            insert.Parameters.Add(Json("settings", d, "settings", "{}"));
            insert.Parameters.Add(Json("descriptor", d, "descriptor", "{}"));
            insert.Parameters.AddWithValue("hash", Text(d, "registrationHash") ?? string.Empty);
            insert.Parameters.Add(Json("origin", d, "origin", null));
            insert.Parameters.AddWithValue("credentialKind", (object?)Text(d, "credentialKind") ?? DBNull.Value);
            insert.Parameters.AddWithValue("credential", Text(d, "defaultCredential") is { } credential ? map(credential) : DBNull.Value);
            insert.Parameters.AddWithValue("enabled", !d.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False);
            insert.Parameters.AddWithValue("sharing", Text(d, "sharing") == "private" ? "private" : "workspace");
            insert.Parameters.AddWithValue("by", by);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("tool", slug, ct);
    }

    private async Task InsertMcpServerAsync(string slug, JsonElement d, string by, Func<string, string> map, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        var named = d.TryGetProperty("headers", out var h) && h.ValueKind == JsonValueKind.Object ? h.Deserialize<Dictionary<string, string>>(Web) : null;
        var headers = (named ?? []).ToDictionary(p => p.Key, p => map(p.Value), StringComparer.Ordinal);
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.mcp_servers (id, workspace_id, slug, name, url, headers, default_risk, tool_risks, allowed_tools, tools, tools_hash,
                    accepted_tools, accepted_tools_hash, accepted_at, accepted_by, enabled, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @name, @url, @headers, @risk, @risks, @allowed, @tools, @toolsHash, @accepted, @acceptedHash,
                    CASE WHEN @acceptedHash IS NULL THEN NULL ELSE @now END, CASE WHEN @acceptedHash IS NULL THEN NULL ELSE @by END, @enabled, @by, @now, @now)
                """);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("slug", slug);
            insert.Parameters.AddWithValue("name", Text(d, "name") ?? slug);
            insert.Parameters.AddWithValue("url", Text(d, "url") ?? string.Empty);
            insert.Parameters.Add(new NpgsqlParameter("headers", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(headers) });
            insert.Parameters.AddWithValue("risk", Text(d, "defaultRisk") ?? "StateChanging");
            insert.Parameters.Add(Json("risks", d, "toolRisks", "{}"));
            insert.Parameters.Add(new NpgsqlParameter("allowed", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = d.TryGetProperty("allowedTools", out var allowed) && allowed.ValueKind == JsonValueKind.Array ? allowed.Deserialize<string[]>(Web)! : DBNull.Value,
            });
            insert.Parameters.Add(Json("tools", d, "tools", "[]"));
            insert.Parameters.Add(new NpgsqlParameter("toolsHash", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)Text(d, "toolsHash") ?? DBNull.Value });
            insert.Parameters.Add(Json("accepted", d, "acceptedTools", "[]"));
            insert.Parameters.Add(new NpgsqlParameter("acceptedHash", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)Text(d, "acceptedToolsHash") ?? DBNull.Value });
            insert.Parameters.AddWithValue("enabled", !d.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False);
            insert.Parameters.AddWithValue("by", by);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("mcp_server", slug, ct);
    }

    private async Task AuditAsync(string kind, string slug, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (actorKind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actor, "studio.catalogue.changed", kind, slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["change"] = "imported" },
        }, ct);
    }

    private static NpgsqlParameter Json(string name, JsonElement d, string property, string? fallback) =>
        new(name, NpgsqlTypes.NpgsqlDbType.Jsonb)
        {
            Value = d.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : (object?)fallback ?? DBNull.Value,
        };

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement Element(JsonObject node) => JsonSerializer.SerializeToElement(node);
}
