using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.Repositories;
using NpgsqlTypes;

namespace Prism.Studio.Stores.PostgreSql.Security;

/// <summary>The host's Data Protection key ring in PostgreSQL (<c>host_data_protection_keys</c>), so that every instance reads what another
/// protected: a secret written by one is read by all. A deployment protects the ring itself at rest, with a certificate or a key service, through
/// Data Protection's own settings.</summary>
public sealed class PostgreSqlXmlRepository(StudioDataSource source) : IXmlRepository
{
    /// <inheritdoc />
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = source.Inner.OpenConnection();
        using var read = new Npgsql.NpgsqlCommand("SELECT xml FROM prism_studio.host_data_protection_keys ORDER BY id", connection);
        using var reader = read.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read())
        {
            elements.Add(XElement.Parse(reader.GetString(0)));
        }

        return elements;
    }

    /// <inheritdoc />
    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var connection = source.Inner.OpenConnection();
        using var write = new Npgsql.NpgsqlCommand("INSERT INTO prism_studio.host_data_protection_keys (friendly_name, xml) VALUES (@name, @xml)", connection);
        write.Parameters.AddWithValue("name", (object?)friendlyName ?? DBNull.Value);
        write.Parameters.AddWithValue("xml", element.ToString(SaveOptions.DisableFormatting));
        write.ExecuteNonQuery();
    }
}

/// <summary>The values of the workspaces' secrets that the Data Protection provider holds (<c>secret_values</c>; L08, section 5): each protected
/// under a purpose of its workspace, so that a value cannot be unprotected as another workspace's. Written and deleted by Studio, read only by the
/// runtime at the moment of use, never by an API.</summary>
public sealed class ProtectedSecretStore(StudioDataSource source, IDataProtectionProvider protection, TimeProvider time) : Infrastructure.Security.ISecretWriter
{
    /// <inheritdoc />
    public bool CanWrite => true;

    /// <inheritdoc />
    public async ValueTask<int> WriteAsync(WorkspaceId workspace, string name, string value, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var version = await WriteAsync(tx, workspace, name, value, ct);
        await tx.CommitAsync(ct);
        return version;
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(WorkspaceId workspace, string name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.secret_values WHERE workspace_id = @w AND name = @n");
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("n", name);
        await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<long> EraseAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.secret_values WHERE workspace_id = @w");
        delete.Parameters.AddWithValue("w", workspace.Value);
        var removed = await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return removed;
    }

    /// <summary>The purpose of the values.</summary>
    public const string Purpose = "Prism.Studio.Secrets.v1";

    private IDataProtector Protector(WorkspaceId workspace) => protection.CreateProtector(Purpose, workspace.Value);

    /// <summary>Writes a value, the first or a new one; its version, 1 for the first. The secret's row must exist.</summary>
    public async ValueTask<int> WriteAsync(StudioTransaction tx, WorkspaceId workspace, string name, string value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentException.ThrowIfNullOrEmpty(value);
        await using var write = tx.Command("""
            INSERT INTO prism_studio.secret_values (workspace_id, name, protected, version, updated_at) VALUES (@w, @n, @p, 1, @now)
            ON CONFLICT (workspace_id, name) DO UPDATE SET protected = EXCLUDED.protected, version = secret_values.version + 1, updated_at = EXCLUDED.updated_at
            RETURNING version
            """);
        write.Parameters.AddWithValue("w", workspace.Value);
        write.Parameters.AddWithValue("n", name);
        write.Parameters.AddWithValue("p", Protector(workspace).Protect(value));
        write.Parameters.AddWithValue("now", time.GetUtcNow());
        return (int)(await write.ExecuteScalarAsync(ct))!;
    }

    /// <summary>Reads a value; null when the provider holds none of that name for the workspace.</summary>
    public async ValueTask<string?> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT protected FROM prism_studio.secret_values WHERE workspace_id = @w AND name = @n");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("n", name);
        return await read.ExecuteScalarAsync(ct) is string protectedValue ? Protector(workspace).Unprotect(protectedValue) : null;
    }

    /// <summary>The number of values the workspace holds.</summary>
    public async ValueTask<long> CountAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var count = tx.Command("SELECT count(*) FROM prism_studio.secret_values WHERE workspace_id = @w");
        count.Parameters.AddWithValue("w", workspace.Value);
        return (long)(await count.ExecuteScalarAsync(ct))!;
    }
}

/// <summary>A key of the host's signing ring, public part only, as <c>/.well-known/jwks.json</c> publishes it.</summary>
public sealed record SigningKeyView(string Kid, JsonObject PublicJwk, DateTimeOffset CreatedAt, DateTimeOffset RetiresAt);

/// <summary>The host's signing keys (<c>signing_keys</c>; L06, section 2.2): ES256 on P-256, the private part protected by Data Protection. A new
/// key is made when the newest is 30 days old; a key keeps verifying for one day after its successor starts signing, and is then dropped from
/// what is published.</summary>
public sealed class SigningKeyRing(StudioDataSource source, IDataProtectionProvider protection, TimeProvider time) : IDisposable
{
    /// <summary>How long a key signs.</summary>
    public static readonly TimeSpan Rotation = TimeSpan.FromDays(30);

    /// <summary>How long a key verifies after its successor starts signing.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromDays(1);

    private const string Purpose = "Prism.Studio.SigningKeys.v1";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Kid, ECDsa Key, DateTimeOffset Until)? _current;

    /// <summary>The key that signs now, made or rotated when due.</summary>
    public async ValueTask<(string Kid, ECDsa Key)> CurrentAsync(CancellationToken ct)
    {
        if (_current is { } held && held.Until > time.GetUtcNow())
        {
            return (held.Kid, held.Key);
        }

        await _gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var newest = (await ReadAsync(ct)).OrderByDescending(k => k.CreatedAt).FirstOrDefault();
            if (newest is null || newest.CreatedAt + Rotation <= now)
            {
                newest = await MakeAsync(now, ct);
            }

            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(protection.CreateProtector(Purpose).Unprotect(Convert.FromBase64String(newest.PrivateKey)), out _);
            _current = (newest.Kid, key, newest.CreatedAt + Rotation);
            return (newest.Kid, key);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The keys that verify now: the current one, and its predecessor for a day after the successor started.</summary>
    public async ValueTask<IReadOnlyList<SigningKeyView>> PublishedAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return [.. (await ReadAsync(ct)).Where(k => k.RetiresAt > now).OrderByDescending(k => k.CreatedAt)
            .Select(k => new SigningKeyView(k.Kid, JsonNode.Parse(k.PublicJwk)!.AsObject(), k.CreatedAt, k.RetiresAt))];
    }

    private async ValueTask<Stored> MakeAsync(DateTimeOffset now, CancellationToken ct)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: false);
        var kid = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Base64Url(parameters.Q.X!) + Base64Url(parameters.Q.Y!))))[..16];
        var jwk = new JsonObject { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = Base64Url(parameters.Q.X!), ["y"] = Base64Url(parameters.Q.Y!), ["kid"] = kid, ["use"] = "sig", ["alg"] = "ES256" };
        var stored = new Stored(kid, Convert.ToBase64String(protection.CreateProtector(Purpose).Protect(key.ExportPkcs8PrivateKey())), jwk.ToJsonString(), now, now + Rotation + Overlap);
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var write = tx.Command("""
            INSERT INTO prism_studio.signing_keys (kid, private_key, public_jwk, created_at, retires_at) VALUES (@kid, @key, @jwk, @at, @retires) ON CONFLICT DO NOTHING
            """);
        write.Parameters.AddWithValue("kid", stored.Kid);
        write.Parameters.AddWithValue("key", stored.PrivateKey);
        write.Parameters.Add(new Npgsql.NpgsqlParameter("jwk", NpgsqlDbType.Jsonb) { Value = stored.PublicJwk });
        write.Parameters.AddWithValue("at", stored.CreatedAt);
        write.Parameters.AddWithValue("retires", stored.RetiresAt);
        await write.ExecuteNonQueryAsync(ct);

        // The predecessor verifies for one day more, and no longer.
        await using var retire = tx.Command("UPDATE prism_studio.signing_keys SET retires_at = least(retires_at, @until) WHERE kid <> @kid");
        retire.Parameters.AddWithValue("kid", stored.Kid);
        retire.Parameters.AddWithValue("until", now + Overlap);
        await retire.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return stored;
    }

    private async ValueTask<IReadOnlyList<Stored>> ReadAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var read = tx.Command("SELECT kid, private_key, public_jwk::text, created_at, retires_at FROM prism_studio.signing_keys");
        await using var reader = await read.ExecuteReaderAsync(ct);
        var keys = new List<Stored>();
        while (await reader.ReadAsync(ct))
        {
            keys.Add(new Stored(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return keys;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _current?.Key.Dispose();
        _gate.Dispose();
    }

    /// <summary>The base64url form of bytes, without padding.</summary>
    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Stored(string Kid, string PrivateKey, string PublicJwk, DateTimeOffset CreatedAt, DateTimeOffset RetiresAt);
}

/// <summary>The data keys that encrypt a workspace's content at rest in Prism-Agents (<c>content_keys</c>; T4.7, the open item of T3.6): one
/// current key for each workspace and purpose, made at its first use and wrapped by Data Protection; a retired key is kept, so that what it wrote
/// stays readable.</summary>
public sealed class ContentKeyStore(StudioDataSource source, IDataProtectionProvider protection, TimeProvider time)
{
    private const string Purpose = "Prism.Studio.ContentKeys.v1";

    /// <summary>The current key of a workspace and purpose, made when it has none: its id and its 32 bytes.</summary>
    public async ValueTask<(string Id, byte[] Material)> CurrentAsync(WorkspaceId workspace, string purpose, CancellationToken ct)
    {
        if (await FindAsync(workspace, purpose, keyId: null, ct) is { } current)
        {
            return current;
        }

        var material = RandomNumberGenerator.GetBytes(32);
        var id = "sk-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var write = tx.Command("""
                INSERT INTO prism_studio.content_keys (workspace_id, purpose, key_id, protected_key, created_at) VALUES (@w, @p, @id, @key, @at) ON CONFLICT DO NOTHING
                """);
            write.Parameters.AddWithValue("w", workspace.Value);
            write.Parameters.AddWithValue("p", purpose);
            write.Parameters.AddWithValue("id", id);
            write.Parameters.AddWithValue("key", Convert.ToBase64String(Protector(workspace, purpose).Protect(material)));
            write.Parameters.AddWithValue("at", time.GetUtcNow());
            await write.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Another instance may have made one first: the one stored is the current one.
        return await FindAsync(workspace, purpose, keyId: null, ct) ?? throw new InvalidOperationException("The content key was not stored.");
    }

    /// <summary>A key by its id; null when the workspace has none of that id.</summary>
    public async ValueTask<(string Id, byte[] Material)?> FindAsync(WorkspaceId workspace, string purpose, string? keyId, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command(keyId is null
            ? "SELECT key_id, protected_key FROM prism_studio.content_keys WHERE workspace_id = @w AND purpose = @p AND retired_at IS NULL"
            : "SELECT key_id, protected_key FROM prism_studio.content_keys WHERE workspace_id = @w AND purpose = @p AND key_id = @id");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("p", purpose);
        if (keyId is not null)
        {
            read.Parameters.AddWithValue("id", keyId);
        }

        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? (reader.GetString(0), Protector(workspace, purpose).Unprotect(Convert.FromBase64String(reader.GetString(1))))
            : null;
    }

    private IDataProtector Protector(WorkspaceId workspace, string purpose) => protection.CreateProtector(Purpose, workspace.Value, purpose);
}

/// <summary>The JSON of the published keys.</summary>
public static class Jwks
{
    /// <summary>The document of <c>/.well-known/jwks.json</c>.</summary>
    public static JsonObject Document(IEnumerable<SigningKeyView> keys) => new() { ["keys"] = new JsonArray([.. keys.Select(k => (JsonNode)k.PublicJwk.DeepClone())]) };

    /// <summary>The serializer options of the document.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
