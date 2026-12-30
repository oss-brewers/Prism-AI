using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Tools;

/// <summary>Where an imported tool came from.</summary>
/// <param name="Kind"><c>openapi</c>.</param>
/// <param name="Document">The description's blob hash.</param>
/// <param name="Operation">The operation's identifier.</param>
public sealed record ToolOriginView(string Kind, string Document, string Operation)
{
    /// <summary>The server of the description the tool was registered with: one of the description's, or the address given in its place. Absent for
    /// a tool registered before it was recorded; an update that leaves the server out keeps the one the tool has.</summary>
    public string? Server { get; init; }
}

/// <summary>An <c>http</c> tool's request, as the catalogue's page shows it.</summary>
/// <param name="Method">The method.</param>
/// <param name="Url">The address, with its placeholders.</param>
public sealed record ToolRequestView(string Method, string Url)
{
    /// <summary>The headers, with their placeholders.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>A tool of the catalogue (STU-CAT-3; L02, section 5), with what the workspace's policy says of it.</summary>
public sealed record ToolView(Guid Id, string Slug, string Name, string Description, string Source, string Risk, ToolDescriptorPlan Descriptor, string RegistrationHash,
    bool Enabled, bool Builtin, string Sharing)
{
    /// <summary>The source's settings.</summary>
    public JsonElement Settings { get; init; }

    /// <summary>The JSON Schema of the arguments, as the model sees it.</summary>
    public JsonElement InputSchema { get; init; }

    /// <summary>An <c>http</c> tool's request.</summary>
    public ToolRequestView? Request { get; init; }

    /// <summary>Where it was imported from.</summary>
    public ToolOriginView? Origin { get; init; }

    /// <summary>The kind of credential it needs.</summary>
    public string? CredentialKind { get; init; }

    /// <summary>The credential it reads when a design names none.</summary>
    public string? Credential { get; init; }

    /// <summary>Whether the workspace's policy allows it (<c>CNV-602</c>).</summary>
    public bool Allowed { get; init; } = true;

    /// <summary>Why the policy does not allow it: the rules it breaks.</summary>
    public IReadOnlyList<string> PolicyRules { get; init; } = [];

    /// <summary>Whether a call waits for a person under the policy.</summary>
    public bool WaitsForApproval { get; init; }

    /// <summary>The rule that makes it wait.</summary>
    public string? ApprovalRule { get; init; }

    /// <summary>Who registered it; <c>system</c> for a built-in tool.</summary>
    public string CreatedBy { get; init; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A tool from one HTTP request with placeholders: <c>{name}</c> in the address, the query, the headers or the body places an argument.</summary>
public sealed record ToolRequestBody
{
    /// <summary>GET, POST, PUT, PATCH or DELETE.</summary>
    public string? Method { get; init; }

    /// <summary>The address.</summary>
    public string? Url { get; init; }

    /// <summary>The query, by parameter.</summary>
    public IReadOnlyDictionary<string, string>? Query { get; init; }

    /// <summary>The headers, by name.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>A JSON template of the body.</summary>
    public JsonElement? Body { get; init; }

    /// <summary>The part of a JSON answer the model is given, as dotted names.</summary>
    public string? ResponsePath { get; init; }

    /// <summary>Where the credential goes: <c>bearer</c>, <c>basic</c>, <c>header:&lt;name&gt;</c> or <c>query:&lt;name&gt;</c>.</summary>
    public string? CredentialPlacement { get; init; }
}

/// <summary>The body of <c>POST /tools</c> and <c>PUT /tools/{slug}</c>: a tool from a request, from an operation of an imported OpenAPI
/// description, or from a source's own settings.</summary>
public sealed record ToolBody
{
    /// <summary>The slug; made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>The name people read.</summary>
    public string? Name { get; init; }

    /// <summary>What the model reads to decide.</summary>
    public string? Description { get; init; }

    /// <summary>The source's kind: <c>http</c>, <c>openapi</c>, or an extension's; <c>http</c> when a request is given.</summary>
    public string? Source { get; init; }

    /// <summary>The source's settings, for a kind other than <c>http</c> and <c>openapi</c>.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>A tool from one request.</summary>
    public ToolRequestBody? Request { get; init; }

    /// <summary>For <c>openapi</c>: the description's blob hash, as <c>POST /tools:from-openapi</c> answered it.</summary>
    public string? Document { get; init; }

    /// <summary>For <c>openapi</c>: the operation.</summary>
    public string? Operation { get; init; }

    /// <summary>For <c>openapi</c>: the server's address, when not the description's first. Left out of an update, the server the tool was
    /// registered with is kept.</summary>
    public string? Server { get; init; }

    /// <summary>The name the model calls; the slug with underscores when absent.</summary>
    public string? ModelName { get; init; }

    /// <summary><c>ReadOnly</c>, <c>StateChanging</c> or <c>Destructive</c>.</summary>
    public string? Risk { get; init; }

    /// <summary>The JSON Schema of the arguments.</summary>
    public JsonElement? InputSchema { get; init; }

    /// <summary>The time limit of one call, in seconds.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>The largest result the model is given.</summary>
    public int? MaxResultBytes { get; init; }

    /// <summary>The credential it reads when a design names none.</summary>
    public string? Credential { get; init; }

    /// <summary>The kind of credential it needs; from the request's placement when absent.</summary>
    public string? CredentialKind { get; init; }

    /// <summary>The arguments a test sends.</summary>
    public JsonElement? TestArguments { get; init; }

    /// <summary><c>workspace</c> or <c>private</c>.</summary>
    public string? Sharing { get; init; }
}

/// <summary>The body of a test: the arguments, and a credential other than the tool's own.</summary>
public sealed record ToolTestBody
{
    /// <summary>The arguments; the tool's test arguments when absent.</summary>
    public JsonElement? Arguments { get; init; }

    /// <summary>The credential to try.</summary>
    public string? Credential { get; init; }
}

/// <summary>The outcome of a test: never a secret, and at most 2,000 characters of what the service answered.</summary>
/// <param name="Outcome"><c>succeeded</c> or <c>failed</c>.</param>
/// <param name="Status">The service's HTTP status, for a tool that calls one.</param>
/// <param name="Result">What the service answered, or why the test failed.</param>
/// <param name="DurationMs">How long the test took.</param>
public sealed record ToolTestView(string Outcome, int? Status, string Result, long DurationMs);

/// <summary>The body of <c>POST /tools:from-openapi</c>: the description itself, or its address.</summary>
public sealed record OpenApiBody
{
    /// <summary>The address of the description.</summary>
    public string? Url { get; init; }

    /// <summary>The description, in JSON.</summary>
    public string? Document { get; init; }
}

/// <summary>An OpenAPI description read: its blob hash, its title and servers, and its operations to choose from.</summary>
public sealed record OpenApiReadView(string Document, string? Title, IReadOnlyList<string> Servers, IReadOnlyList<OpenApiOperationView> Items);

/// <summary>A workspace's tools (T8.2): registered from a request, from an imported OpenAPI description, or from a source's settings, each validated
/// against its source's schema and checks; built-in tools seeded and only switched on or off; tried without code; and refused deletion while a live
/// version pins them. A builder reads and tries them, an administrator registers them and switches them on and off (design 08, section 3); one is
/// changed by an administrator or the owner, by whoever made it, or by one granted editor on it, and deleted by them or one granted owner on it
/// (L08, section 3.2). A private tool is read by whoever made it, by an administrator or the owner, and by one granted a role on it.</summary>
public sealed partial class ToolService(StudioDataSource source, ToolStore store, IWorkspaceContext workspace, IPolicyReader policies, IStudioAuditor audit,
    TimeProvider time, IServiceProvider services)
{
    /// <summary>The most characters of a test's answer.</summary>
    public const int MaxReportedBody = 2000;

    /// <summary>The largest OpenAPI description.</summary>
    public const int MaxDescriptionBytes = 4 * 1024 * 1024;

    private static readonly string[] Risks = ["ReadOnly", "StateChanging", "Destructive"];

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex ModelName();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    /// <summary>The tools the caller may see.</summary>
    public async Task<Result<Page<ToolView>>> ListAsync(CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        var principal = workspace.RequirePrincipal();
        var policy = await policies.GetEffectiveAsync(ct);
        var rows = await store.ReadAsync(principal.Workspace, null, ct);
        var seen = new List<ToolView>();
        foreach (var row in rows)
        {
            if (await CatalogueResources.SeesAsync(workspace, Permissions, row, ct))
            {
                seen.Add(View(row, policy));
            }
        }

        return new Page<ToolView>(seen);
    }

    /// <summary>A tool.</summary>
    public async Task<Result<ToolView>> GetAsync(string slug, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        return await FindAsync(slug, ct) is { } row ? View(row, await policies.GetEffectiveAsync(ct)) : NotFound();
    }

    /// <summary>Registers a tool.</summary>
    public async Task<Result<ToolView>> CreateAsync(ToolBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var principal = workspace.RequirePrincipal();
        await store.EnsureBuiltinsAsync(principal.Workspace, ct);
        var made = await RegistrationAsync(body?.Slug ?? Slugify(body?.Name ?? body?.Operation), body, ct);
        if (!made.IsSuccess)
        {
            return made.Error;
        }

        var tool = made.Value;
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.tools (id, workspace_id, slug, name, description, source_kind, source_settings, descriptor, registration_hash, origin,
                                                credential_kind, default_credential, sharing_scope, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @name, @description, @kind, @settings, @descriptor, @hash, @origin, @credentialKind, @credential, @sharing, @by, @now, @now)
                ON CONFLICT (workspace_id, slug) DO NOTHING
                """);
            Bind(insert, tool);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("by", principal.Subject);
            insert.Parameters.AddWithValue("now", now);
            if (await insert.ExecuteNonQueryAsync(ct) == 0)
            {
                return new Error("studio.validation", $"The workspace has a tool called '{tool.Slug}'.", ErrorKind.Conflict)
                {
                    Fields = [new FieldError("slug", "taken", $"The workspace has a tool called '{tool.Slug}'.")],
                };
            }

            await tx.CommitAsync(ct);
        }

        await AuditAsync(tool.Slug, null, tool.RegistrationHash, ct);
        return (await GetAsync(tool.Slug, ct)).Value;
    }

    /// <summary>Changes a tool's registration; a built-in tool is not edited.</summary>
    public async Task<Result<ToolView>> UpdateAsync(string slug, ToolBody? body, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return Administrator() ?? NotFound();
        }

        if (!await CatalogueResources.MayAsync(workspace, Permissions, Permission.Edit, CatalogueResources.Of(existing), existing.CreatedBy, ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator, the owner, whoever made the tool, or one granted editor or owner on it changes it.");
        }

        if (existing.Builtin)
        {
            return Invalid("source", "A built-in tool is not edited: switch it off instead.");
        }

        var made = await RegistrationAsync(slug, body, ct, existing);
        if (!made.IsSuccess)
        {
            return made.Error;
        }

        var tool = made.Value;
        await using (var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct))
        {
            await using var update = tx.Command("""
                UPDATE prism_studio.tools SET name = @name, description = @description, source_kind = @kind, source_settings = @settings, descriptor = @descriptor,
                       registration_hash = @hash, origin = @origin, credential_kind = @credentialKind, default_credential = @credential, sharing_scope = @sharing,
                       updated_at = @now
                 WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug
                """);
            Bind(update, tool);
            update.Parameters.AddWithValue("now", time.GetUtcNow());
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync(slug, existing.RegistrationHash, tool.RegistrationHash, ct);
        return (await GetAsync(slug, ct)).Value;
    }

    /// <summary>Switches a tool on or off; a design that names a tool switched off does not publish.</summary>
    public async Task<Result<ToolView>> EnableAsync(string slug, bool enabled, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return NotFound();
        }

        await using (var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct))
        {
            await using var update = tx.Command("UPDATE prism_studio.tools SET enabled = @enabled, updated_at = @now WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
            update.Parameters.AddWithValue("enabled", enabled);
            update.Parameters.AddWithValue("now", time.GetUtcNow());
            update.Parameters.AddWithValue("slug", slug);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync(slug, existing.RegistrationHash, existing.RegistrationHash, ct, new() { ["enabled"] = enabled ? "true" : "false" });
        return (await GetAsync(slug, ct)).Value;
    }

    /// <summary>Deletes a tool: refused while a live version pins it (<c>studio.catalogue.in_use</c>, with the versions), and for a built-in tool.</summary>
    public async Task<Result<bool>> DeleteAsync(string slug, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } existing)
        {
            return Administrator() ?? NotFound();
        }

        if (!await CatalogueResources.MayAsync(workspace, Permissions, Permission.Delete, CatalogueResources.Of(existing), existing.CreatedBy, ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator, the owner, whoever made the tool, or one granted owner on it deletes it.");
        }

        if (existing.Builtin)
        {
            return Invalid("slug", "A built-in tool is not deleted: switch it off instead.");
        }

        await using (var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct))
        {
            var live = await LiveVersionsAsync(tx, slug, ct);
            if (live.Count > 0)
            {
                return StudioErrors.Create(StudioErrors.CatalogueInUse, $"Live versions use the tool '{slug}': {string.Join(", ", live)}.") with
                {
                    Details = new Dictionary<string, string> { ["tool"] = slug, ["versions"] = string.Join(",", live) },
                };
            }

            await using (var delete = tx.Command("DELETE FROM prism_studio.tools WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug"))
            {
                delete.Parameters.AddWithValue("slug", slug);
                await delete.ExecuteNonQueryAsync(ct);
            }

            // The grants on it go with it (L08, section 3.2: no grant names what is not there).
            await ResourceGrantRows.RemoveAsync(tx, workspace.RequireWorkspace(), ResourceKinds.Tool, [existing.Id.ToString("D")], ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync(slug, existing.RegistrationHash, null, ct);
        return true;
    }

    /// <summary>Tries a tool through its source's test, with the arguments given or its own; the answer never holds a secret, and at most 2,000
    /// characters of what the service said.</summary>
    public async Task<Result<ToolTestView>> TestAsync(string slug, ToolTestBody? body, CancellationToken ct)
    {
        if (Builder() is { } refused)
        {
            return refused;
        }

        if (await FindAsync(slug, ct) is not { } row)
        {
            return NotFound();
        }

        if (body?.Credential is { } credential && !await CredentialExistsAsync(credential, ct))
        {
            return Invalid("credential", $"The workspace has no credential or secret called '{credential}'.");
        }

        return await RunTestAsync(row, body?.Arguments, body?.Credential, ct);
    }

    /// <summary>Tries a tool with a credential: the test of <c>POST /tool-credentials/{name}:test</c>.</summary>
    internal async Task<Result<ToolTestView>> TestWithAsync(string credential, string? slug, CancellationToken ct)
    {
        var rows = await store.ReadAsync(workspace.RequireWorkspace(), slug, ct);
        var row = slug is null ? rows.FirstOrDefault(r => r.DefaultCredential == credential && r.Enabled) : rows.Count > 0 ? rows[0] : null;
        if (row is null)
        {
            return slug is null
                ? Invalid("tool", $"No tool reads the credential '{credential}': name a tool to try it with.")
                : NotFound();
        }

        return await RunTestAsync(row, null, credential, ct);
    }

    /// <summary>Reads an OpenAPI description, keeps it as a blob, and lists its operations.</summary>
    public async Task<Result<OpenApiReadView>> ReadOpenApiAsync(OpenApiBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        string text;
        if (body?.Document is { Length: > 0 } given)
        {
            text = given;
        }
        else if (body?.Url is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https")
        {
            if (services.GetService<GuardedHttpClientFactory>() is not { } clients)
            {
                return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host cannot fetch a description: send the description itself.");
            }

            try
            {
                using var client = clients.CreateClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                {
                    return Invalid("url", $"The address answered {(int)response.StatusCode}.");
                }

                (text, _) = await CappedContent.ReadAsStringAsync(response, MaxDescriptionBytes, timeout.Token);
            }
            catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Invalid("url", "The description could not be fetched from that address.");
            }
        }
        else
        {
            return Invalid("document", "Send the description, or the http or https address it is at.");
        }

        var bytes = OpenApiImport.BytesOf(text);
        if (bytes.Length > MaxDescriptionBytes)
        {
            return Invalid("document", $"A description is at most {MaxDescriptionBytes / (1024 * 1024)} MiB.");
        }

        var (document, problem) = OpenApiImport.Parse(text);
        if (document is null)
        {
            return Invalid("document", problem!);
        }

        var hash = OpenApiImport.HashOf(bytes);
        await using (var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct))
        {
            await using var keep = tx.Command("""
                INSERT INTO prism_studio.blobs (workspace_id, hash, size_bytes, media_type, content, created_at) VALUES (@w, @hash, @size, 'application/json', @content, @now)
                ON CONFLICT (workspace_id, hash) DO NOTHING
                """);
            keep.Parameters.AddWithValue("w", workspace.RequireWorkspace().Value);
            keep.Parameters.AddWithValue("hash", hash);
            keep.Parameters.AddWithValue("size", (long)bytes.Length);
            keep.Parameters.AddWithValue("content", bytes);
            keep.Parameters.AddWithValue("now", time.GetUtcNow());
            await keep.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return new OpenApiReadView(hash, OpenApiImport.Title(document), OpenApiImport.Servers(document), OpenApiImport.Operations(document));
    }

    internal async Task<ToolRow?> FindAsync(string slug, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        return (await store.ReadAsync(principal.Workspace, slug, ct)) is [var row, ..] && await CatalogueResources.SeesAsync(workspace, Permissions, row, ct) ? row : null;
    }

    internal static ToolView View(ToolRow row, EffectivePolicy policy)
    {
        var findings = new PolicyJudge(policy).Tool(row.Descriptor.Name, row.Descriptor.Risk);
        var waits = policy.Approvals.TryGetValue(row.Descriptor.Risk, out var rule) && rule.Required;
        return new ToolView(row.Id, row.Slug, row.Name, row.Description, row.SourceKind, row.Descriptor.Risk, row.Descriptor, row.RegistrationHash, row.Enabled,
            row.Builtin, row.Sharing)
        {
            Settings = row.Settings,
            InputSchema = row.Descriptor.ParameterSchema,
            Request = row.SourceKind == "http" ? RequestOf(row.Settings) : null,
            Origin = row.Origin is { ValueKind: JsonValueKind.Object } origin ? origin.Deserialize<ToolOriginView>(PlanJson.Options) : null,
            CredentialKind = row.CredentialKind,
            Credential = row.DefaultCredential,
            Allowed = findings.Count == 0,
            PolicyRules = [.. findings.Select(f => f.Code)],
            WaitsForApproval = waits,
            ApprovalRule = waits ? $"approvals.{row.Descriptor.Risk}" : null,
            CreatedBy = row.CreatedBy,
            CreatedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt,
        };
    }

    private static ToolRequestView? RequestOf(JsonElement settings) =>
        settings.TryGetProperty("method", out var method) && settings.TryGetProperty("url", out var url)
            ? new ToolRequestView(method.GetString() ?? "GET", url.GetString() ?? string.Empty)
            {
                Headers = settings.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object
                    ? headers.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal)
                    : null,
            }
            : null;

    private sealed record Registration(string Slug, string Name, string Description, string SourceKind, JsonElement Settings, ToolDescriptorPlan Descriptor,
        string RegistrationHash, JsonElement? Origin, string? CredentialKind, string? Credential, string Sharing);

    // A registration from a body: its source's kind and settings, checked against the source's schema and its own checks, and the descriptor. An
    // update gives the tool as it is, so that an imported tool keeps the server it was registered with when the body names none.
    private async Task<Result<Registration>> RegistrationAsync(string? slug, ToolBody? body, CancellationToken ct, ToolRow? existing = null)
    {
        if (slug is null || !Slug().IsMatch(slug))
        {
            return Invalid("slug", "A slug is lower-case letters, digits and hyphens, starting with a letter, at most 63 characters.");
        }

        var name = body?.Name?.Trim() is { Length: > 0 } given ? given : slug;
        if (name.Length > 100)
        {
            return Invalid("name", "A tool's name is at most 100 characters.");
        }

        string kind;
        JsonElement settings;
        JsonElement? origin = null;
        var description = body?.Description;
        var schema = body?.InputSchema;
        var risk = body?.Risk;
        var openApi = body?.Source == "openapi" || body?.Document is not null;
        if (openApi)
        {
            if (body!.Document is not { Length: 64 } blob || body.Operation is not { Length: > 0 } operation)
            {
                return Invalid("document", "An imported tool names the description, as its import answered, and the operation.");
            }

            if (await DescriptionAsync(blob, ct) is not { } text || OpenApiImport.Parse(text).Document is not { } document)
            {
                return Invalid("document", "The workspace has no such description: import it again.");
            }

            // The server: the one the body names; on an update that names none, the one the tool was registered with; otherwise the description's first.
            var server = body.Server is { Length: > 0 } named ? named : RegisteredServer(existing, document, operation);
            var (tool, problem) = OpenApiImport.Tool(document, operation, server);
            if (tool is null)
            {
                return Invalid(problem!.StartsWith("The description names no", StringComparison.Ordinal) ? "server" : "operation", problem);
            }

            server ??= OpenApiImport.Servers(document) is [var first, ..] ? first : null;

            kind = "http";
            settings = WithTestArguments(tool.Settings, body.TestArguments);
            if (body.Request?.CredentialPlacement is { } placement)
            {
                var node = JsonNode.Parse(settings.GetRawText())!.AsObject();
                node["credentialPlacement"] = placement;
                settings = JsonSerializer.SerializeToElement(node);
            }

            description ??= tool.Description;
            schema ??= tool.ParameterSchema;
            risk ??= tool.Operation.Risk;
            origin = JsonSerializer.SerializeToElement(new ToolOriginView("openapi", blob, tool.Operation.Id) { Server = server }, PlanJson.Options);
        }
        else if (body?.Request is { } request)
        {
            kind = body.Source ?? "http";
            var node = new JsonObject { ["method"] = request.Method?.ToUpperInvariant(), ["url"] = request.Url };
            if (request.Query is { Count: > 0 } query)
            {
                node["query"] = new JsonObject(query.Select(q => KeyValuePair.Create(q.Key, (JsonNode?)q.Value)));
            }

            if (request.Headers is { Count: > 0 } headers)
            {
                node["headers"] = new JsonObject(headers.Select(h => KeyValuePair.Create(h.Key, (JsonNode?)h.Value)));
            }

            if (request.Body is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } template)
            {
                node["body"] = JsonNode.Parse(template.GetRawText());
            }

            if (request.ResponsePath is { Length: > 0 } path)
            {
                node["responsePath"] = path;
            }

            if (request.CredentialPlacement is { Length: > 0 } placement)
            {
                node["credentialPlacement"] = placement;
            }

            settings = WithTestArguments(JsonSerializer.SerializeToElement(node), body.TestArguments);
            risk ??= request.Method?.ToUpperInvariant() switch { "GET" => "ReadOnly", "DELETE" => "Destructive", _ => "StateChanging" };
        }
        else if (body?.Source is { Length: > 0 } other)
        {
            kind = other;
            settings = body.Settings is { ValueKind: JsonValueKind.Object } given2 ? given2.Clone() : PlanJson.EmptyObject;
            settings = WithTestArguments(settings, body.TestArguments);
        }
        else
        {
            return Invalid("source", "A tool is made from a request, from an operation of an OpenAPI description, or from a source's settings.");
        }

        if (store.Sources.FirstOrDefault(s => s.Kind == kind) is not { } toolSource)
        {
            var kinds = string.Join(", ", store.Sources.Select(s => s.Kind).Order(StringComparer.Ordinal));
            return Invalid("source", $"No tool source of the kind '{kind}' is installed{(kinds.Length > 0 ? $": one of {kinds}" : string.Empty)}.");
        }

        if (PlanSchema.Validate(toolSource.SettingsSchema, settings) is { Count: > 0 } errors)
        {
            return new Error("studio.validation", "The settings are outside the source's schema.", ErrorKind.Validation)
            {
                Fields = [.. errors.Select(e => new FieldError("settings" + e.Path.TrimStart('$'), "schema", e.Message))],
            };
        }

        risk ??= "StateChanging";
        if (!Risks.Contains(risk))
        {
            return Invalid("risk", "A tool's risk is ReadOnly, StateChanging or Destructive.");
        }

        var parameters = schema is { ValueKind: JsonValueKind.Object } s ? s.Clone() : JsonElement.Parse("""{"type":"object","properties":{}}""");
        if (!parameters.TryGetProperty("type", out var type) || type.GetString() != "object")
        {
            return Invalid("inputSchema", "A tool's arguments are a JSON Schema of type object.");
        }

        var modelName = body!.ModelName ?? slug.Replace('-', '_');
        if (!ModelName().IsMatch(modelName))
        {
            return Invalid("modelName", "The name the model calls is letters, digits, underscores and hyphens, at most 64 characters.");
        }

        if (body.TimeoutSeconds is < 1 or > 600)
        {
            return Invalid("timeoutSeconds", "A call's time limit is 1 to 600 seconds.");
        }

        if (body.MaxResultBytes is < 1 or > 1_048_576)
        {
            return Invalid("maxResultBytes", "A result is limited to 1 byte to 1 MiB.");
        }

        if (body.Credential is { } credential && !await CredentialExistsAsync(credential, ct))
        {
            return Invalid("credential", $"The workspace has no credential or secret called '{credential}'.");
        }

        var credentialKind = body.CredentialKind ?? (body.Credential is null ? null : KindOfPlacement(settings));
        var descriptor = new ToolDescriptorPlan
        {
            Name = modelName,
            Description = description?.Trim() is { Length: > 0 } d ? d : name,
            ParameterSchema = parameters,
            Risk = risk,
            TimeoutSeconds = body.TimeoutSeconds ?? 60,
            MaxResultBytes = body.MaxResultBytes ?? 65536,
            CredentialKinds = credentialKind is null ? [] : [credentialKind],
        };
        if (descriptor.Description.Length > 4000)
        {
            return Invalid("description", "A tool's description is at most 4,000 characters.");
        }

        var plan = new ToolPlan(slug, string.Empty) { Source = new ToolSourcePlan(kind) { Settings = settings }, Descriptor = descriptor, Credential = body.Credential };
        if (toolSource.Check(plan) is { Count: > 0 } faults)
        {
            return new Error("studio.validation", faults[0], ErrorKind.Validation) { Fields = [.. faults.Select(f => new FieldError("settings", "invalid", f))] };
        }

        var sharing = body.Sharing ?? "workspace";
        if (sharing is not ("workspace" or "private"))
        {
            return Invalid("sharing", "A tool is shared with the workspace or private.");
        }

        return new Registration(slug, name, descriptor.Description, kind, settings, descriptor, ToolStore.HashOf(kind, settings, descriptor), origin, credentialKind,
            body.Credential, sharing);
    }

    // The server an imported tool was registered with: the one its origin records, or, for a tool registered before the server was recorded, the
    // one its address shows when it is the same operation's.
    private static string? RegisteredServer(ToolRow? existing, JsonObject document, string operation)
    {
        if (existing?.Origin is not { ValueKind: JsonValueKind.Object } stored || stored.Deserialize<ToolOriginView>(PlanJson.Options) is not { Kind: "openapi" } origin)
        {
            return null;
        }

        if (origin.Server is { Length: > 0 } recorded)
        {
            return recorded;
        }

        return origin.Operation == operation && existing.Settings.ValueKind == JsonValueKind.Object && existing.Settings.TryGetProperty("url", out var url)
            && url.ValueKind == JsonValueKind.String
            ? OpenApiImport.ServerOf(document, operation, url.GetString()!)
            : null;
    }

    private static string? KindOfPlacement(JsonElement settings) =>
        settings.TryGetProperty("credentialPlacement", out var placement) && placement.GetString() is { } text
            ? text.Split(':')[0]
            : "bearer";

    private static JsonElement WithTestArguments(JsonElement settings, JsonElement? arguments)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } given)
        {
            return settings;
        }

        var node = JsonNode.Parse(settings.GetRawText())!.AsObject();
        node["testArguments"] = JsonNode.Parse(given.GetRawText());
        return JsonSerializer.SerializeToElement(node);
    }

    private static void Bind(NpgsqlCommand command, Registration tool)
    {
        command.Parameters.AddWithValue("slug", tool.Slug);
        command.Parameters.AddWithValue("name", tool.Name);
        command.Parameters.AddWithValue("description", tool.Description);
        command.Parameters.AddWithValue("kind", tool.SourceKind);
        command.Parameters.Add(new NpgsqlParameter("settings", NpgsqlDbType.Jsonb) { Value = tool.Settings.GetRawText() });
        command.Parameters.Add(new NpgsqlParameter("descriptor", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(tool.Descriptor, PlanJson.Options) });
        command.Parameters.AddWithValue("hash", tool.RegistrationHash);
        command.Parameters.Add(new NpgsqlParameter("origin", NpgsqlDbType.Jsonb) { Value = tool.Origin is { } o ? o.GetRawText() : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("credentialKind", NpgsqlDbType.Text) { Value = (object?)tool.CredentialKind ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("credential", NpgsqlDbType.Text) { Value = (object?)tool.Credential ?? DBNull.Value });
        command.Parameters.AddWithValue("sharing", tool.Sharing);
    }

    private async Task<Result<ToolTestView>> RunTestAsync(ToolRow row, JsonElement? arguments, string? credential, CancellationToken ct)
    {
        if (store.Sources.FirstOrDefault(s => s.Kind == row.SourceKind) is not { } toolSource)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, $"No tool source of the kind '{row.SourceKind}' is installed in this host.");
        }

        var plan = row.Plan with
        {
            Source = new ToolSourcePlan(row.SourceKind) { Settings = WithTestArguments(row.Settings, arguments) },
            Credential = credential ?? row.DefaultCredential,
        };
        var ws = workspace.RequireWorkspace();
        var read = new List<string>();
        var secrets = services.GetService<ProtectedSecretStore>();
        var activation = new ToolActivation(ws, services)
        {
            Agent = "studio.tool-test",
            ReadCredential = async (name, token) =>
            {
                var value = (secrets is null ? null : await secrets.ReadAsync(ws, name, token)) ?? throw new InvalidOperationException($"The credential '{name}' has no value this host can read.");

                read.Add(value);
                return value;
            },
        };
        var started = Stopwatch.GetTimestamp();
        ToolTestResult result;
        try
        {
            result = await toolSource.TestAsync(plan, activation, ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result = new ToolTestResult(false, failure.Message);
        }

        var message = result.Message;
        foreach (var secret in read.Where(v => v.Length > 0))
        {
            message = message.Replace(secret, "[secret]", StringComparison.Ordinal);
        }

        if (message.Length > MaxReportedBody)
        {
            message = message[..MaxReportedBody];
        }

        return new ToolTestView(result.Succeeded ? "succeeded" : "failed", result.Status, message, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private async Task<string?> DescriptionAsync(string hash, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("SELECT content FROM prism_studio.blobs WHERE workspace_id = prism_studio.current_workspace() AND hash = @hash");
        read.Parameters.AddWithValue("hash", hash);
        return await read.ExecuteScalarAsync(ct) is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
    }

    private async Task<bool> CredentialExistsAsync(string name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT EXISTS (SELECT 1 FROM prism_studio.tool_credentials WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
                OR EXISTS (SELECT 1 FROM prism_studio.secrets WHERE workspace_id = prism_studio.current_workspace() AND name = @name)
            """);
        read.Parameters.AddWithValue("name", name);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    // The live versions that pin a tool, or another kind of the pins (mcpServers: T8.3): the version an app runs, or the design's live version, as
    // solution/design@number.
    internal static async Task<IReadOnlyList<string>> LiveVersionsAsync(StudioTransaction tx, string slug, CancellationToken ct, string pins = "tools")
    {
        await using var read = tx.Command("""
            SELECT s.slug, d.slug, v.number FROM prism_studio.design_versions v
              JOIN prism_studio.designs d ON d.id = v.design_id AND d.deleted_at IS NULL
              JOIN prism_studio.solutions s ON s.id = d.solution_id
             WHERE v.workspace_id = prism_studio.current_workspace() AND v.pins -> @pins ? @slug
               AND (d.live_version = v.number OR EXISTS (SELECT 1 FROM prism_studio.apps a WHERE a.design_id = v.design_id AND a.live_version = v.number))
             ORDER BY s.slug, d.slug, v.number
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("pins", pins);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var versions = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            versions.Add(string.Create(CultureInfo.InvariantCulture, $"{reader.GetString(0)}/{reader.GetString(1)}@{reader.GetInt32(2)}"));
        }

        return versions;
    }

    private async Task AuditAsync(string slug, string? before, string? after, CancellationToken ct, Dictionary<string, string>? more = null)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        var details = new Dictionary<string, string>(more ?? [], StringComparer.Ordinal);
        if (before is not null)
        {
            details["before"] = before;
        }

        if (after is not null)
        {
            details["after"] = after;
        }

        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "tool", slug, "success", time.GetUtcNow())
        {
            Details = details,
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    private static string? Slugify(string? name) => name is null ? null : NotSlug().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-') is { Length: > 0 } s
        ? (char.IsAsciiLetter(s[0]) ? s : "t-" + s)[..Math.Min(63, (char.IsAsciiLetter(s[0]) ? s : "t-" + s).Length)].TrimEnd('-')
        : null;

    // The check of L08, section 3.1, when the host has one: without it the role and the making decide.
    private IPermissionService? Permissions => services.GetService<IPermissionService>();

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's tools.")
        : null;

    private Error? Builder() => Member() ?? (!workspace.Holds(Permission.Create)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner tries a tool.")
        : null);

    private Error? Administrator() => Member() ?? (!workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes the workspace's tools.")
        : null);

    private static Error NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such tool.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The routes of tools (design 08, section 2.3).</summary>
public sealed class ToolEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var tools = endpoints.MapWorkspaceGroup("tools", "Catalogue");
        tools.MapGet("/", async (ToolService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListTools").WithSummary("The workspace's tools, with their risk and what the policy says of each.").Produces<Page<ToolView>>();
        tools.MapPost("/", async (ToolService service, [FromBody] ToolBody? body, CancellationToken ct) => Created(await service.CreateAsync(body, ct)))
            .WithName("CreateTool").WithSummary("Registers a tool: from one request with placeholders, from an operation of an imported OpenAPI description, or from a source's settings.")
            .Produces<ToolView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        tools.MapGet("/{slug}", async (ToolService service, string slug, CancellationToken ct) => (await service.GetAsync(slug, ct)).ToHttpResult())
            .WithName("GetTool").WithSummary("A tool.").Produces<ToolView>().ProducesProblem(StatusCodes.Status404NotFound);
        tools.MapPut("/{slug}", async (ToolService service, string slug, [FromBody] ToolBody? body, CancellationToken ct) => (await service.UpdateAsync(slug, body, ct)).ToHttpResult())
            .WithName("UpdateTool").WithSummary("Changes a tool's registration; a version published before keeps the registration it pinned.")
            .Produces<ToolView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        tools.MapDelete("/{slug}", async (ToolService service, string slug, CancellationToken ct) => NoContent(await service.DeleteAsync(slug, ct)))
            .WithName("DeleteTool").WithSummary("Deletes a tool that no live version pins.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        tools.MapPost("/{slug}:enable", async (ToolService service, string slug, CancellationToken ct) => (await service.EnableAsync(slug, true, ct)).ToHttpResult())
            .WithName("EnableTool").WithSummary("Switches a tool on.").Produces<ToolView>().ProducesProblem(StatusCodes.Status404NotFound);
        tools.MapPost("/{slug}:disable", async (ToolService service, string slug, CancellationToken ct) => (await service.EnableAsync(slug, false, ct)).ToHttpResult())
            .WithName("DisableTool").WithSummary("Switches a tool off: a design that names it does not publish.").Produces<ToolView>().ProducesProblem(StatusCodes.Status404NotFound);
        tools.MapPost("/{slug}:test", async (ToolService service, string slug, [FromBody] ToolTestBody? body, CancellationToken ct) => (await service.TestAsync(slug, body, ct)).ToHttpResult())
            .WithName("TestTool").WithSummary("Tries a tool through its source: the outcome and the status, never a secret, and at most 2,000 characters of the answer.")
            .Produces<ToolTestView>().ProducesProblem(StatusCodes.Status404NotFound);
        endpoints.MapWorkspaceGroup("tools:from-openapi", "Catalogue")
            .MapPost("/", async (ToolService service, [FromBody] OpenApiBody? body, CancellationToken ct) => (await service.ReadOpenApiAsync(body, ct)).ToHttpResult())
            .WithName("ReadOpenApiDescription").WithSummary("Reads an OpenAPI description, keeps it, and lists its operations to register as tools.")
            .Produces<OpenApiReadView>().ProducesProblem(StatusCodes.Status400BadRequest);
    }

    private static IResult Created<T>(Result<T> result) => result.IsSuccess ? Results.Json(result.Value, statusCode: StatusCodes.Status201Created) : result.Error!.ToProblem();

    private static IResult NoContent(Result<bool> result) => result.IsSuccess ? Results.NoContent() : result.Error!.ToProblem();
}
