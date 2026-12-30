using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Workspaces.Credentials;

/// <summary>A secret as the API shows it: its name and kind, never its value.</summary>
public sealed record SecretView(string Name, string Kind, int Version, DateTimeOffset CreatedAt, string CreatedBy)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>When its value last changed.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>What keeps the secret for itself, when Studio made it for an app's webhook, an outbound webhook or a channel that still exists;
    /// absent for a secret a person wrote. A managed secret is written, rotated and deleted where its owner is, never through the secrets'
    /// routes.</summary>
    public SecretManager? ManagedBy { get; init; }
}

/// <summary>What keeps a secret for itself (L08, section 5): the webhook of an app, an outbound webhook of the workspace, or a channel.</summary>
/// <param name="Kind"><c>webhook</c>, <c>webhook_subscription</c> or <c>channel</c>.</param>
/// <param name="Id">Its identifier: the app's for a webhook, the subscription's, the channel's.</param>
public sealed record SecretManager(string Kind, string Id)
{
    /// <summary>The kinds.</summary>
    public const string Webhook = "webhook", WebhookSubscription = "webhook_subscription", Channel = "channel";

    /// <summary>A name for people: the app's for a webhook, the subscription's description when it has one, the channel's.</summary>
    public string? Name { get; init; }

    /// <summary>The app a webhook or a channel belongs to.</summary>
    public Guid? App { get; init; }
}

/// <summary>The body of <c>PUT /secrets/{name}</c>.</summary>
public sealed record SecretBody
{
    /// <summary>The value. Never echoed, logged or audited.</summary>
    public string? Value { get; init; }

    /// <summary>What kind of value it is.</summary>
    public string? Kind { get; init; }

    /// <summary>What it is for.</summary>
    public string? Description { get; init; }
}

/// <summary>Keys, embed tokens and secrets (L08, sections 1.2 and 5). Until permissions arrive (T4.3), <c>ManageKeys</c> and <c>ManageCatalogue</c>
/// are the role administrator or owner, and an embed token is made by a builder.</summary>
public sealed partial class CredentialService(CredentialStore store, StudioDataSource source, IEnumerable<ISecretWriter> writers, IStudioAuditor audit,
    IWorkspaceContext workspace, TimeProvider time)
{
    /// <summary>The kinds of secret.</summary>
    public static IReadOnlyList<string> SecretKinds { get; } = ["opaque", "api-key", "password", "token", "certificate", "connection-string"];

    /// <summary>The longest value of a secret.</summary>
    public const int MaxSecretBytes = 64 * 1024;

    /// <summary>Makes a key.</summary>
    public async Task<Result<MadeCredential<ApiKeyView>>> CreateKeyAsync(ApiKeyBody? body, CancellationToken ct)
    {
        if (Keys() is { } refused)
        {
            return refused;
        }

        if (body?.Name is not { Length: > 0 and <= 100 } name)
        {
            return Invalid("name", "A key has a name of 1 to 100 characters.");
        }

        if (body.ExpiresAt is { } expires && expires <= time.GetUtcNow())
        {
            return Invalid("expiresAt", "A key expires in the future.");
        }

        // The scope's permissions (L08, section 1.2), kept by their names: each is a permission, and none is more than its maker's role holds.
        var scope = new List<string>();
        foreach (var named in body.Permissions ?? [])
        {
            if (!KeyScopes.TryParse(named, out var permission))
            {
                return Invalid("permissions", $"'{named}' is not a permission of a key's scope. The permissions are {string.Join(", ", KeyScopes.Names)}.");
            }

            if (workspace.Role is not { } role || !RolePermissions.Of(role).Contains(permission))
            {
                return StudioErrors.Create(StudioErrors.AuthForbidden, $"A key's scope holds no more than its maker may do, and the maker's role does not hold {KeyScopes.NameOf(permission)}.") with
                {
                    Details = new Dictionary<string, string> { ["permission"] = KeyScopes.NameOf(permission) },
                };
            }

            if (!scope.Contains(KeyScopes.NameOf(permission)))
            {
                scope.Add(KeyScopes.NameOf(permission));
            }
        }

        var principal = workspace.RequirePrincipal();
        var made = await store.CreateKeyAsync(principal.Workspace, name, scope, body.Apps ?? [], body.ExpiresAt, principal.Subject, ct);
        await AuditAsync("studio.key.created", "api_key", made.Credential.Prefix, new() { ["prefix"] = made.Credential.Prefix, ["scope"] = string.Join(' ', made.Credential.Permissions) }, ct);
        return made;
    }

    /// <summary>The keys.</summary>
    public async Task<Result<IReadOnlyList<ApiKeyView>>> ListKeysAsync(CancellationToken ct) =>
        Keys() is { } refused ? refused : Result.Success(await store.ListKeysAsync(workspace.RequireWorkspace(), ct));

    /// <summary>Revokes a key.</summary>
    public async Task<Result<bool>> RevokeKeyAsync(Guid id, CancellationToken ct)
    {
        if (Keys() is { } refused)
        {
            return refused;
        }

        if (await store.RevokeAsync(workspace.RequireWorkspace(), id, embed: false, ct) is not { } prefix)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such key.");
        }

        await AuditAsync("studio.key.revoked", "api_key", prefix, new() { ["prefix"] = prefix }, ct);
        return true;
    }

    /// <summary>Makes an embed token for one app.</summary>
    public async Task<Result<MadeCredential<EmbedTokenView>>> CreateEmbedTokenAsync(EmbedTokenBody? body, CancellationToken ct)
    {
        if (Publisher() is { } refused)
        {
            return refused;
        }

        if (body?.App is not { } app)
        {
            return Invalid("app", "An embed token opens one app.");
        }

        if (body.Name is not { Length: > 0 and <= 100 } name)
        {
            return Invalid("name", "A token has a name of 1 to 100 characters.");
        }

        if (body.Origins is not { Count: > 0 and <= 20 } origins || origins.Any(o => !IsOrigin(o)))
        {
            return Invalid("origins", "A token names 1 to 20 origins, each a scheme and a host, such as https://shop.example.");
        }

        var principal = workspace.RequirePrincipal();
        var made = await store.CreateEmbedTokenAsync(principal.Workspace, app, name, [.. origins.Select(o => EmbedOrigins.Normalise(o)!).Distinct(StringComparer.Ordinal)],
            body.ExpiresAt, principal.Subject, ct);
        if (made is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such app.");
        }

        await AuditAsync("studio.key.created", "embed_token", made.Credential.Prefix, new() { ["prefix"] = made.Credential.Prefix, ["scope"] = $"app:{app}" }, ct);
        return made;
    }

    /// <summary>The embed tokens.</summary>
    public async Task<Result<IReadOnlyList<EmbedTokenView>>> ListEmbedTokensAsync(CancellationToken ct) =>
        Publisher() is { } refused ? refused : Result.Success(await store.ListEmbedTokensAsync(workspace.RequireWorkspace(), ct));

    /// <summary>Revokes an embed token.</summary>
    public async Task<Result<bool>> RevokeEmbedTokenAsync(Guid id, CancellationToken ct)
    {
        if (Publisher() is { } refused)
        {
            return refused;
        }

        if (await store.RevokeAsync(workspace.RequireWorkspace(), id, embed: true, ct) is not { } prefix)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such token.");
        }

        await AuditAsync("studio.key.revoked", "embed_token", prefix, new() { ["prefix"] = prefix }, ct);
        return true;
    }

    /// <summary>Writes a secret's value, the first or a new one: the value is never echoed, logged or audited, only the name.</summary>
    public async Task<Result<SecretView>> PutSecretAsync(string name, SecretBody? body, CancellationToken ct)
    {
        if (Catalogue() is { } refused)
        {
            return refused;
        }

        if (!SecretName().IsMatch(name))
        {
            return Invalid("name", "A secret's name is lower-case letters, digits and hyphens, starting with a letter, at most 63 characters.");
        }

        if (body?.Value is not { Length: > 0 } value || Encoding.UTF8.GetByteCount(value) > MaxSecretBytes)
        {
            return Invalid("value", $"A secret has a value of 1 byte to {MaxSecretBytes / 1024} KiB.");
        }

        var kind = body.Kind ?? "opaque";
        if (!SecretKinds.Contains(kind))
        {
            return Invalid("kind", $"A secret's kind is one of {string.Join(", ", SecretKinds)}.");
        }

        if (writers.FirstOrDefault(w => w.CanWrite) is not { } writer)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "The host's secret provider cannot be written by Studio: the operator fills it.");
        }

        var principal = workspace.RequirePrincipal();
        if (await ListSecretsCoreAsync(principal.Workspace, ct, name) is [{ ManagedBy: { } manager }, ..])
        {
            return Managed(name, manager, "its value changes there");
        }

        var now = time.GetUtcNow();
        bool created;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.secrets (workspace_id, name, description, kind, created_by, created_at, updated_at) VALUES (@w, @n, @d, @k, @by, @now, @now)
                ON CONFLICT (workspace_id, name) DO UPDATE SET kind = EXCLUDED.kind, description = coalesce(EXCLUDED.description, secrets.description),
                       version = secrets.version + 1, updated_at = EXCLUDED.updated_at
                RETURNING (xmax = 0)
                """);
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("n", name);
            upsert.Parameters.AddWithValue("d", (object?)body.Description ?? DBNull.Value);
            upsert.Parameters.AddWithValue("k", kind);
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", now);
            created = (bool)(await upsert.ExecuteScalarAsync(ct))!;
            await tx.CommitAsync(ct);
        }

        await writer.WriteAsync(principal.Workspace, name, value, ct);
        await AuditAsync(created ? "studio.secret.set" : "studio.secret.rotated", "secret", name, new() { ["name"] = name }, ct);
        return (await ListSecretsCoreAsync(principal.Workspace, ct)).Single(s => s.Name == name);
    }

    /// <summary>The secrets' names and kinds.</summary>
    public async Task<Result<IReadOnlyList<SecretView>>> ListSecretsAsync(CancellationToken ct) =>
        Creator() is { } refused ? refused : Result.Success(await ListSecretsCoreAsync(workspace.RequireWorkspace(), ct));

    /// <summary>Deletes a secret; a tool credential that names it stops it, and so does the webhook, the outbound webhook or the channel that
    /// keeps it for itself, while that exists.</summary>
    public async Task<Result<bool>> DeleteSecretAsync(string name, CancellationToken ct)
    {
        if (Catalogue() is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        if (await ListSecretsCoreAsync(ws, ct, name) is [{ ManagedBy: { } manager }, ..])
        {
            return Managed(name, manager, "it is deleted with it");
        }

        foreach (var writer in writers.Where(w => w.CanWrite))
        {
            await writer.DeleteAsync(ws, name, ct);
        }

        await using var tx = await source.BeginForAsync(ws, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.secrets WHERE workspace_id = @w AND name = @n");
        delete.Parameters.AddWithValue("w", ws.Value);
        delete.Parameters.AddWithValue("n", name);
        try
        {
            if (await delete.ExecuteNonQueryAsync(ct) == 0)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such secret.");
            }

            await tx.CommitAsync(ct);
        }
        catch (Npgsql.PostgresException exception) when (exception.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation)
        {
            return StudioErrors.Create(StudioErrors.CatalogueInUse, "A tool credential names the secret: remove it first.");
        }

        await AuditAsync("studio.secret.deleted", "secret", name, new() { ["name"] = name }, ct);
        return true;
    }

    // The secrets, or the one of a name, each with what keeps it for itself: a secret a trigger or a channel made is named by its row (the
    // current secret, or the one before a rotation while both sign), so that it is marked exactly while its owner exists.
    private async Task<IReadOnlyList<SecretView>> ListSecretsCoreAsync(WorkspaceId ws, CancellationToken ct, string? only = null)
    {
        await using var tx = await source.BeginForAsync(ws, ct);
        await using var read = tx.Command("""
            SELECT s.name, s.kind, s.version, s.created_at, s.created_by, s.description, s.updated_at, o.kind, o.id, o.name, o.app
              FROM prism_studio.secrets s
              LEFT JOIN LATERAL (
                    SELECT 'webhook' AS kind, w.app_id::text AS id, a.name AS name, w.app_id AS app
                      FROM prism_studio.webhooks w JOIN prism_studio.apps a ON a.id = w.app_id
                     WHERE w.workspace_id = s.workspace_id AND s.name IN (w.secret_name, w.previous_secret_name)
                    UNION ALL
                    SELECT 'webhook_subscription', ws.id::text, ws.description, NULL::uuid
                      FROM prism_studio.webhook_subscriptions ws
                     WHERE ws.workspace_id = s.workspace_id AND s.name IN (ws.secret_name, ws.previous_secret_name)
                    UNION ALL
                    SELECT 'channel', c.id::text, c.name, c.app_id
                      FROM prism_studio.channels c
                     WHERE c.workspace_id = s.workspace_id AND c.secret_name = s.name
                     LIMIT 1) o ON true
             WHERE s.workspace_id = @w AND (@only::text IS NULL OR s.name = @only)
             ORDER BY s.name
            """);
        read.Parameters.AddWithValue("w", ws.Value);
        read.Parameters.Add(new Npgsql.NpgsqlParameter("only", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)only ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        var secrets = new List<SecretView>();
        while (await reader.ReadAsync(ct))
        {
            secrets.Add(new SecretView(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetString(4))
            {
                Description = reader.IsDBNull(5) ? null : reader.GetString(5),
                UpdatedAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                ManagedBy = reader.IsDBNull(7) ? null : new SecretManager(reader.GetString(7), reader.GetString(8))
                {
                    Name = reader.IsDBNull(9) ? null : reader.GetString(9),
                    App = reader.IsDBNull(10) ? null : reader.GetGuid(10),
                },
            });
        }

        return secrets;
    }

    private async Task AuditAsync(string action, string targetKind, string target, Dictionary<string, string> details, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, targetKind, target, "success", time.GetUtcNow())
        {
            Details = details,
            TraceId = System.Diagnostics.Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    // A secret that a webhook, an outbound webhook or a channel keeps for itself is not the secrets' routes' to change (studio.catalogue.in_use).
    private static Error Managed(string name, SecretManager manager, string where)
    {
        var owner = manager.Kind switch
        {
            SecretManager.Webhook => $"the webhook of the app '{manager.Name ?? manager.Id}'",
            SecretManager.WebhookSubscription => $"the outbound webhook {manager.Id}",
            _ => $"the channel '{manager.Name ?? manager.Id}'",
        };
        return StudioErrors.Create(StudioErrors.CatalogueInUse, $"The secret '{name}' belongs to {owner}: {where}.") with
        {
            Details = new Dictionary<string, string> { ["managedBy"] = manager.Kind, ["id"] = manager.Id },
        };
    }

    private Error? Keys() => Refused(Permission.ManageKeys, "Only an administrator or the owner manages API keys.");

    private Error? Catalogue() => Refused(Permission.ManageCatalogue, "Only an administrator or the owner writes or deletes a secret.");

    private Error? Publisher() => workspace.HoldsOnOwn(Permission.Publish) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner manages embed tokens.");

    private Error? Creator() => Refused(Permission.Create, "Only a builder, an administrator or the owner reads the secrets' names.");

    private Error? Refused(Permission permission, string message) => workspace.Holds(permission) ? null : StudioErrors.Create(StudioErrors.AuthForbidden, message);

    // An origin and nothing more (T9.2): it becomes a page's frame-ancestors and is compared with a request's Origin in its one form.
    private static bool IsOrigin(string origin) => EmbedOrigins.Normalise(origin) is not null;

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex SecretName();
}

/// <summary>Mints service tokens (L06, section 2.2): ES256 by the host's key ring, the claims of the design, a lifetime of five minutes, kept for a
/// principal and audience for half of it.</summary>
public sealed class ServiceTokenSource(SigningKeyRing keys, ServiceTokenOptions options, TimeProvider time) : IServiceTokenSource
{
    /// <summary>The longest life of a token.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>The audience of the design part's runtime routes (L09, section 7), which a runtime host calls as itself, with no permission.</summary>
    public const string StudioAudience = "prism-studio";

    /// <summary>The audiences.</summary>
    public static IReadOnlyList<string> Audiences { get; } = [PermissionMap.Gateway, PermissionMap.Agents, PermissionMap.Workflow, PermissionMap.Rag, StudioAudience];

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask<string> MintAsync(Principal principal, string audience, CancellationToken ct) => MintAsync(principal, audience, sharedKey: null, ct);

    /// <inheritdoc />
    public ValueTask<string> MintSharedAsync(Principal principal, string audience, byte[] sharedKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sharedKey);
        return sharedKey.Length < 32
            ? throw new ArgumentException("A shared key has at least 256 bits.", nameof(sharedKey))
            : MintAsync(principal, audience, sharedKey, ct);
    }

    private async ValueTask<string> MintAsync(Principal principal, string audience, byte[]? sharedKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!Audiences.Contains(audience))
        {
            throw new ArgumentException($"'{audience}' is not an audience of a service token.", nameof(audience));
        }

        var now = time.GetUtcNow();
        var permissions = principal.Permissions.Where(PermissionsOf(audience).Contains).Order(StringComparer.Ordinal).ToArray();
        var signedBy = sharedKey is null ? "ring" : Convert.ToHexString(SHA256.HashData(sharedKey));
        var key = $"{principal.Workspace.Value}\n{principal.Subject}\n{principal.Kind}\n{audience}\n{string.Join(',', permissions)}\n{string.Join(',', principal.Groups)}\n{signedBy}";
        if (_cache.TryGetValue(key, out var cached) && cached.Until > now)
        {
            return cached.Token;
        }

        JsonObject header;
        Func<byte[], byte[]> sign;
        if (sharedKey is null)
        {
            var (kid, signer) = await keys.CurrentAsync(ct);
            header = new JsonObject { ["alg"] = "ES256", ["typ"] = "JWT", ["kid"] = kid };
            sign = input => signer.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        else
        {
            // A binding whose Prism-RAG cannot read Studio's published keys trusts a key the two share (T10.1): HS256 by that key, the same claims.
            header = new JsonObject { ["alg"] = "HS256", ["typ"] = "JWT" };
            sign = input => HMACSHA256.HashData(sharedKey, input);
        }

        var payload = new JsonObject
        {
            ["iss"] = options.Issuer,
            ["aud"] = audience,
            ["sub"] = principal.Subject,
            ["tenant_id"] = principal.Workspace.Value,
            ["groups"] = new JsonArray([.. principal.Groups.Select(g => (JsonNode)g)]),
            ["prism_permission"] = new JsonArray([.. permissions.Select(p => (JsonNode)p)]),
            ["prism_principal_kind"] = principal.Kind.ToString().ToLowerInvariant(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + Lifetime).ToUnixTimeSeconds(),
            ["jti"] = Guid.CreateVersion7(now).ToString("N"),
        };
        if (principal.Kind == PrincipalKind.App && principal.Subject.StartsWith("app:", StringComparison.Ordinal))
        {
            payload["prism_app"] = principal.Subject[4..];
        }

        // What the components' reference hosts read, so that each validates Studio's tokens by configuration alone (T12.3): Prism Gateway's
        // authoriser reads the tenant from prism_tenant (STU-DEP-11), and Prism-Agents reads a decider's groups from role.
        if (audience == PermissionMap.Gateway)
        {
            payload["prism_tenant"] = principal.Workspace.Value;
        }
        else if (audience == PermissionMap.Agents && principal.Groups.Count > 0)
        {
            payload["role"] = new JsonArray([.. principal.Groups.Select(g => (JsonNode)g)]);
        }

        var signingInput = $"{SigningKeyRing.Base64Url(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{SigningKeyRing.Base64Url(Encoding.UTF8.GetBytes(payload.ToJsonString()))}";
        var signature = sign(Encoding.ASCII.GetBytes(signingInput));
        var token = $"{signingInput}.{SigningKeyRing.Base64Url(signature)}";
        _cache[key] = (token, now + (Lifetime / 2));
        return token;
    }

    private static HashSet<string> PermissionsOf(string audience) => audience == StudioAudience ? [] : Enum.GetValues<WorkspaceRole>().SelectMany(r => PermissionMap.For(r, audience))
        .Concat(PermissionMap.ForApp(audience)).Concat(PermissionMap.SystemReasons.SelectMany(s => PermissionMap.ForSystem(s, audience))).ToHashSet(StringComparer.Ordinal);
}

/// <summary>The settings of service tokens.</summary>
public sealed class ServiceTokenOptions
{
    /// <summary>The issuer: the design part's public address.</summary>
    public string Issuer { get; init; } = "https://studio.invalid";
}

/// <summary>The routes of keys, embed tokens and secrets (L09, section 3.8), and the public keys of service tokens.</summary>
public sealed class CredentialEndpoints : IEndpointModule
{
    /// <summary>Where the public keys are published.</summary>
    public const string JwksPath = "/.well-known/jwks.json";

    /// <summary>Where the discovery document of the issuer of service tokens is published.</summary>
    public const string DiscoveryPath = "/.well-known/openid-configuration";

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var keys = endpoints.MapWorkspaceGroup("keys", "Keys");
        keys.MapPost("/", async (CredentialService service, [FromBody] ApiKeyBody? body, CancellationToken ct) => Created(await service.CreateKeyAsync(body, ct)))
            .WithName("CreateApiKey").WithSummary("Makes an API key; its value is in this answer and nowhere else.")
            .Produces<MadeCredential<ApiKeyView>>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        keys.MapGet("/", async (CredentialService service, CancellationToken ct) => (await service.ListKeysAsync(ct)).ToHttpResult())
            .WithName("ListApiKeys").WithSummary("The workspace's API keys, without their values.").Produces<IReadOnlyList<ApiKeyView>>().ProducesProblem(StatusCodes.Status403Forbidden);
        keys.MapDelete("/{id:guid}", async (CredentialService service, Guid id, CancellationToken ct) => NoContent(await service.RevokeKeyAsync(id, ct)))
            .WithName("RevokeApiKey").WithSummary("Revokes an API key.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        var embeds = endpoints.MapWorkspaceGroup("embed-tokens", "Keys");
        embeds.MapPost("/", async (CredentialService service, [FromBody] EmbedTokenBody? body, CancellationToken ct) => Created(await service.CreateEmbedTokenAsync(body, ct)))
            .WithName("CreateEmbedToken").WithSummary("Makes a token that opens one app from the pages of its origins; its value is in this answer and nowhere else.")
            .Produces<MadeCredential<EmbedTokenView>>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        embeds.MapGet("/", async (CredentialService service, CancellationToken ct) => (await service.ListEmbedTokensAsync(ct)).ToHttpResult())
            .WithName("ListEmbedTokens").WithSummary("The workspace's embed tokens, without their values.").Produces<IReadOnlyList<EmbedTokenView>>();
        embeds.MapDelete("/{id:guid}", async (CredentialService service, Guid id, CancellationToken ct) => NoContent(await service.RevokeEmbedTokenAsync(id, ct)))
            .WithName("RevokeEmbedToken").WithSummary("Revokes an embed token.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        var secrets = endpoints.MapWorkspaceGroup("secrets", "Secrets");
        secrets.MapPut("/{name}", async (CredentialService service, string name, [FromBody] SecretBody? body, CancellationToken ct) => (await service.PutSecretAsync(name, body, ct)).ToHttpResult())
            .WithName("PutSecret").WithSummary("Writes a secret's value, which is never read back.")
            .Produces<SecretView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status501NotImplemented);
        secrets.MapGet("/", async (CredentialService service, CancellationToken ct) => (await service.ListSecretsAsync(ct)).ToHttpResult())
            .WithName("ListSecrets").WithSummary("The workspace's secrets: names and kinds, never values.").Produces<IReadOnlyList<SecretView>>();
        secrets.MapDelete("/{name}", async (CredentialService service, string name, CancellationToken ct) => NoContent(await service.DeleteSecretAsync(name, ct)))
            .WithName("DeleteSecret").WithSummary("Deletes a secret.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapGet(JwksPath, async (SigningKeyRing ring, CancellationToken ct) =>
                Results.Text(Jwks.Document(await ring.PublishedAsync(ct)).ToJsonString(), "application/json"))
            .WithName("GetJwks").WithTags("Keys").WithSummary("The public keys that verify Studio's service tokens.").AllowAnonymous();

        // The discovery document of the issuer of service tokens (T12.3), so that a component's host validates them by configuration alone: its
        // bearer scheme's Authority is the design part's address, and it finds the keys above through this document. The issuer is the public
        // address the tokens name; the keys are at the address the caller reached, which a component in another container can reach where it
        // cannot reach the public one (http://localhost:8080 is the component itself there). Not part of Studio's API.
        endpoints.MapGet(DiscoveryPath, (HttpRequest request, ServiceTokenOptions options) => Results.Text(new JsonObject
        {
            ["issuer"] = options.Issuer,
            ["jwks_uri"] = $"{request.Scheme}://{request.Host}{request.PathBase}{JwksPath}",
            ["id_token_signing_alg_values_supported"] = new JsonArray("ES256"),
            ["response_types_supported"] = new JsonArray("token"),
            ["subject_types_supported"] = new JsonArray("public"),
        }.ToJsonString(), "application/json"))
            .WithName("GetServiceTokenDiscovery").AllowAnonymous().ExcludeFromDescription();
    }

    private static IResult Created<T>(Result<T> result) => result.IsSuccess ? Results.Json(result.Value, statusCode: StatusCodes.Status201Created) : result.Error!.ToProblem();

    private static IResult NoContent(Result<bool> result) => result.IsSuccess ? Results.NoContent() : result.Error!.ToProblem();
}
