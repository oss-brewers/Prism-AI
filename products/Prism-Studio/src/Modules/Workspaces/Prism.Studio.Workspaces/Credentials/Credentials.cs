using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Credentials;

/// <summary>An API key as the API shows it: never its value, which is shown once, when it is made.</summary>
public sealed record ApiKeyView(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, string CreatedBy)
{
    /// <summary>The permissions of its scope.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>The apps of its scope, beyond those open to keys.</summary>
    public IReadOnlyList<Guid> Apps { get; init; } = [];

    /// <summary>When it expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>When it was last used, to the minute.</summary>
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>When it was revoked.</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>Whether it has not been used for 90 days.</summary>
    public bool Stale { get; init; }
}

/// <summary>An embed token as the API shows it.</summary>
public sealed record EmbedTokenView(Guid Id, Guid App, string Name, string Prefix, IReadOnlyList<string> Origins, DateTimeOffset CreatedAt, string CreatedBy)
{
    /// <summary>When it expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>When it was last used, to the minute.</summary>
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>When it was revoked.</summary>
    public DateTimeOffset? RevokedAt { get; init; }
}

/// <summary>A credential just made: its value, shown this once, and what it is.</summary>
public sealed record MadeCredential<T>(string Value, T Credential);

/// <summary>The body of <c>POST /keys</c>.</summary>
public sealed record ApiKeyBody
{
    /// <summary>A name for people.</summary>
    public string? Name { get; init; }

    /// <summary>The permissions of its scope.</summary>
    public IReadOnlyList<string>? Permissions { get; init; }

    /// <summary>The apps of its scope, beyond those open to keys.</summary>
    public IReadOnlyList<Guid>? Apps { get; init; }

    /// <summary>When it expires; never when null.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>The body of <c>POST /embed-tokens</c>.</summary>
public sealed record EmbedTokenBody
{
    /// <summary>The one app it opens.</summary>
    public Guid? App { get; init; }

    /// <summary>A name for people.</summary>
    public string? Name { get; init; }

    /// <summary>The origins a page that embeds the app is served from, such as <c>https://shop.example</c>.</summary>
    public IReadOnlyList<string>? Origins { get; init; }

    /// <summary>When it expires; never when null.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>The caller a credential names: a key, or an embed token with its one app.</summary>
/// <param name="Principal">The key's or the token's principal: <c>key:&lt;prefix&gt;</c> or <c>embed:&lt;prefix&gt;</c>.</param>
/// <param name="Apps">The apps it may reach beyond those open to keys; the one app of an embed token.</param>
public sealed record CredentialCaller(Principal Principal, IReadOnlyList<Guid> Apps);

/// <summary>What an embed token presented to a public route names (T9.2): its principal in its app's workspace, its one app, and the origins of the
/// pages that may embed it.</summary>
/// <param name="Principal">The token's principal: <c>embed:&lt;prefix&gt;</c>, in the workspace of its app.</param>
/// <param name="App">The one app it opens.</param>
/// <param name="Origins">The origins of the pages that may embed the app, each a scheme and a host.</param>
public sealed record EmbedCaller(Principal Principal, Guid App, IReadOnlyList<string> Origins)
{
    /// <summary>The token's lookup prefix.</summary>
    public string Prefix => Principal.Subject["embed:".Length..];
}

/// <summary>API keys and embed tokens (L08, sections 1 and 1.2): each stored as its prefix and the SHA-256 of the whole, found by its prefix in the
/// workspace the request's path names, compared in constant time, refused once revoked or expired. Its last use is written at most once a
/// minute.</summary>
public sealed class CredentialStore(StudioDataSource source, TimeProvider time)
{
    private readonly Stores.PostgreSql.Security.EmbedTokenDirectory _directory = new(source);

    /// <summary>How long without use before a key is flagged.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(90);

    /// <summary>The caller a presented credential names in a workspace, or the error to answer: <c>studio.auth.required</c> for any credential
    /// that is not valid there, without saying why.</summary>
    public async ValueTask<Result<CredentialCaller>> ResolveAsync(WorkspaceId workspace, string presented, string? origin, CancellationToken ct)
    {
        if (CredentialFormat.Parse(presented) is not { } parsed)
        {
            return Invalid();
        }

        var embed = parsed.Kind == CredentialFormat.EmbedToken;
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command(embed
            ? "SELECT id, hash, expires_at, revoked_at, last_used_at, ARRAY[app_id], origins FROM prism_studio.embed_tokens WHERE workspace_id = @w AND prefix = @p"
            : "SELECT id, hash, expires_at, revoked_at, last_used_at, apps, NULL::text[] FROM prism_studio.api_keys WHERE workspace_id = @w AND prefix = @p");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("p", parsed.Prefix);
        Guid id;
        Guid[] apps;
        DateTimeOffset? lastUsed;
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct) || !CredentialFormat.Matches(presented, reader.GetFieldValue<byte[]>(1))
                || (!reader.IsDBNull(2) && reader.GetFieldValue<DateTimeOffset>(2) <= time.GetUtcNow()) || !reader.IsDBNull(3))
            {
                return Invalid();
            }

            if (embed && (origin is null || !reader.GetFieldValue<string[]>(6).Contains(origin.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)))
            {
                return Invalid();
            }

            id = reader.GetGuid(0);
            apps = reader.GetFieldValue<Guid[]>(5);
            lastUsed = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4);
        }

        var now = time.GetUtcNow();
        if (lastUsed is null || now - lastUsed > TimeSpan.FromMinutes(1))
        {
            await using var touch = tx.Command($"UPDATE prism_studio.{(embed ? "embed_tokens" : "api_keys")} SET last_used_at = @now WHERE id = @id");
            touch.Parameters.AddWithValue("id", id);
            touch.Parameters.AddWithValue("now", now);
            await touch.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return new CredentialCaller(new Principal(workspace, (embed ? "embed:" : "key:") + parsed.Prefix, PrincipalKind.Service), apps);
    }

    /// <summary>The app an embed token presented to a public route opens, in whichever workspace holds it (T9.2; L08, section 2: the workspace is the
    /// app's, and the path does not name one), or <c>studio.auth.required</c> for any token that is not valid, without saying why. The origin of the
    /// request is checked by the caller against <see cref="EmbedCaller.Origins"/>.</summary>
    public async ValueTask<Result<EmbedCaller>> ResolveEmbedAsync(string presented, CancellationToken ct)
    {
        if (CredentialFormat.Parse(presented) is not { Kind: CredentialFormat.EmbedToken } parsed
            || await _directory.WorkspaceOfAsync(parsed.Prefix, ct) is not { } workspace)
        {
            return Invalid();
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT id, hash, expires_at, revoked_at, last_used_at, app_id, origins FROM prism_studio.embed_tokens WHERE workspace_id = @w AND prefix = @p");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("p", parsed.Prefix);
        Guid id;
        Guid app;
        string[] origins;
        DateTimeOffset? lastUsed;
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct) || !CredentialFormat.Matches(presented, reader.GetFieldValue<byte[]>(1))
                || (!reader.IsDBNull(2) && reader.GetFieldValue<DateTimeOffset>(2) <= time.GetUtcNow()) || !reader.IsDBNull(3))
            {
                return Invalid();
            }

            id = reader.GetGuid(0);
            lastUsed = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4);
            app = reader.GetGuid(5);
            origins = reader.GetFieldValue<string[]>(6);
        }

        var now = time.GetUtcNow();
        if (lastUsed is null || now - lastUsed > TimeSpan.FromMinutes(1))
        {
            await using var touch = tx.Command("UPDATE prism_studio.embed_tokens SET last_used_at = @now WHERE id = @id");
            touch.Parameters.AddWithValue("id", id);
            touch.Parameters.AddWithValue("now", now);
            await touch.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return new EmbedCaller(new Principal(workspace, "embed:" + parsed.Prefix, PrincipalKind.Service), app, origins);
    }

    /// <summary>The workspace of a presented API key, for a route whose address names none (the OpenAI form, T9.5): found by the key's lookup
    /// prefix, which is unique across workspaces; null for anything that is not a live key's. The key is not checked here: the caller resolves
    /// it in the workspace found, as every route does.</summary>
    public async ValueTask<WorkspaceId?> WorkspaceOfKeyAsync(string presented, CancellationToken ct)
    {
        if (CredentialFormat.Parse(presented) is not { Kind: CredentialFormat.ApiKey } parsed)
        {
            return null;
        }

        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT prism_studio.api_key_workspace(@p)");
        read.Parameters.AddWithValue("p", parsed.Prefix);
        return await read.ExecuteScalarAsync(ct) is string workspace && WorkspaceId.TryParse(workspace, out var found) ? found : null;
    }

    /// <summary>Makes an API key; its value is in the result and nowhere else.</summary>
    public async ValueTask<MadeCredential<ApiKeyView>> CreateKeyAsync(WorkspaceId workspace, string name, IReadOnlyList<string> permissions, IReadOnlyList<Guid> apps,
        DateTimeOffset? expiresAt, string createdBy, CancellationToken ct)
    {
        var (value, prefix, hash) = CredentialFormat.New(CredentialFormat.ApiKey);
        var view = new ApiKeyView(Guid.CreateVersion7(time.GetUtcNow()), name, prefix, time.GetUtcNow(), createdBy) { Permissions = permissions, Apps = apps, ExpiresAt = expiresAt };
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.api_keys (id, workspace_id, name, prefix, hash, permissions, apps, expires_at, created_by, created_at)
            VALUES (@id, @w, @name, @prefix, @hash, @permissions, @apps, @expires, @by, @at)
            """);
        insert.Parameters.AddWithValue("id", view.Id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("name", name);
        insert.Parameters.AddWithValue("prefix", prefix);
        insert.Parameters.AddWithValue("hash", hash);
        insert.Parameters.AddWithValue("permissions", permissions.ToArray());
        insert.Parameters.AddWithValue("apps", apps.ToArray());
        insert.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = (object?)expiresAt ?? DBNull.Value });
        insert.Parameters.AddWithValue("by", createdBy);
        insert.Parameters.AddWithValue("at", view.CreatedAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return new MadeCredential<ApiKeyView>(value, view);
    }

    /// <summary>Makes an embed token for one app; its value is in the result and nowhere else. Null when the workspace has no such app.</summary>
    public async ValueTask<MadeCredential<EmbedTokenView>?> CreateEmbedTokenAsync(WorkspaceId workspace, Guid app, string name, IReadOnlyList<string> origins,
        DateTimeOffset? expiresAt, string createdBy, CancellationToken ct)
    {
        var (value, prefix, hash) = CredentialFormat.New(CredentialFormat.EmbedToken);
        var view = new EmbedTokenView(Guid.CreateVersion7(time.GetUtcNow()), app, name, prefix, origins, time.GetUtcNow(), createdBy) { ExpiresAt = expiresAt };
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.embed_tokens (id, workspace_id, app_id, name, prefix, hash, origins, expires_at, created_by, created_at)
            SELECT @id, @w, a.id, @name, @prefix, @hash, @origins, @expires, @by, @at FROM prism_studio.apps a WHERE a.workspace_id = @w AND a.id = @app
            """);
        insert.Parameters.AddWithValue("id", view.Id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("app", app);
        insert.Parameters.AddWithValue("name", name);
        insert.Parameters.AddWithValue("prefix", prefix);
        insert.Parameters.AddWithValue("hash", hash);
        insert.Parameters.AddWithValue("origins", origins.ToArray());
        insert.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = (object?)expiresAt ?? DBNull.Value });
        insert.Parameters.AddWithValue("by", createdBy);
        insert.Parameters.AddWithValue("at", view.CreatedAt);
        if (await insert.ExecuteNonQueryAsync(ct) == 0)
        {
            return null;
        }

        await tx.CommitAsync(ct);
        return new MadeCredential<EmbedTokenView>(value, view);
    }

    /// <summary>The workspace's keys, newest first.</summary>
    public async ValueTask<IReadOnlyList<ApiKeyView>> ListKeysAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT id, name, prefix, created_at, created_by, permissions, apps, expires_at, last_used_at, revoked_at FROM prism_studio.api_keys
             WHERE workspace_id = @w ORDER BY created_at DESC
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var keys = new List<ApiKeyView>();
        var now = time.GetUtcNow();
        while (await reader.ReadAsync(ct))
        {
            var created = reader.GetFieldValue<DateTimeOffset>(3);
            DateTimeOffset? lastUsed = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8);
            keys.Add(new ApiKeyView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), created, reader.GetString(4))
            {
                Permissions = reader.GetFieldValue<string[]>(5),
                Apps = reader.GetFieldValue<Guid[]>(6),
                ExpiresAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                LastUsedAt = lastUsed,
                RevokedAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                Stale = now - (lastUsed ?? created) > StaleAfter,
            });
        }

        return keys;
    }

    /// <summary>The workspace's embed tokens, newest first.</summary>
    public async ValueTask<IReadOnlyList<EmbedTokenView>> ListEmbedTokensAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT id, app_id, name, prefix, origins, created_at, created_by, expires_at, last_used_at, revoked_at FROM prism_studio.embed_tokens
             WHERE workspace_id = @w ORDER BY created_at DESC
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var tokens = new List<EmbedTokenView>();
        while (await reader.ReadAsync(ct))
        {
            tokens.Add(new EmbedTokenView(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<string[]>(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetString(6))
            {
                ExpiresAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                LastUsedAt = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                RevokedAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            });
        }

        return tokens;
    }

    /// <summary>Revokes a key or a token; its prefix, or null when the workspace has none of that identifier.</summary>
    public async ValueTask<string?> RevokeAsync(WorkspaceId workspace, Guid id, bool embed, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var revoke = tx.Command($"UPDATE prism_studio.{(embed ? "embed_tokens" : "api_keys")} SET revoked_at = coalesce(revoked_at, @now) WHERE workspace_id = @w AND id = @id RETURNING prefix");
        revoke.Parameters.AddWithValue("w", workspace.Value);
        revoke.Parameters.AddWithValue("id", id);
        revoke.Parameters.AddWithValue("now", time.GetUtcNow());
        var prefix = (string?)await revoke.ExecuteScalarAsync(ct);
        await tx.CommitAsync(ct);
        return prefix;
    }

    private static Error Invalid() => StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid.");
}
