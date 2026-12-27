using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Prism.Studio.Apps.Running;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Apps.Triggers;

/// <summary>What the triggers of T9.4 share: the caller a schedule, a webhook or an event starts a run as, the run's input from a JSON document, the
/// secrets they make, and their audit records.</summary>
internal static class TriggerSupport
{
    /// <summary>The caller of a trigger's run: the app's own principal carries it (L07, section 8).</summary>
    public static Caller CallerFor(WorkspaceId workspace, Guid app) => new(CallerKind.Trigger, new Principal(workspace, $"app:{app}", PrincipalKind.App));

    /// <summary>A run's input from a JSON document (L07, section 7.2, step 5): an object is the form's fields, and its <c>text</c> or <c>query</c>
    /// the message, else the object itself as text so that an agent reads it; any other document is the message.</summary>
    public static AppInput InputOf(JsonElement document)
    {
        if (document.ValueKind == JsonValueKind.Object)
        {
            var text = Text(document, "text") ?? Text(document, "query") ?? document.GetRawText();
            return new AppInput(text) { Fields = document.Clone() };
        }

        return new AppInput(document.ValueKind == JsonValueKind.String ? document.GetString() ?? string.Empty : document.GetRawText());
    }

    /// <summary>A schedule's stored input, <c>{ text, fields }</c>, as a run's.</summary>
    public static AppInput StoredInputOf(JsonElement input)
    {
        var text = input.ValueKind == JsonValueKind.Object ? Text(input, "text") ?? string.Empty : string.Empty;
        var fields = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object ? f.Clone() : Plans.PlanJson.EmptyObject;
        return new AppInput(text) { Fields = fields };
    }

    /// <summary>A random secret: 32 bytes as URL-safe base 64, 43 characters.</summary>
    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The hex SHA-256 of a text.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The hex HMAC-SHA256 of <c>&lt;t&gt;.&lt;body&gt;</c> under a secret (L07, section 7.2).</summary>
    public static string Sign(string secret, long timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
    }

    /// <summary>The header <c>X-Prism-Signature</c> of a body at a time: <c>t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c>, with one <c>v1</c> for each
    /// secret, so that a receiver that holds either during a rotation accepts it.</summary>
    public static string SignatureHeader(IEnumerable<string> secrets, long timestamp, ReadOnlySpan<byte> body)
    {
        var text = new StringBuilder("t=").Append(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var secret in secrets)
        {
            text.Append(",v1=").Append(Sign(secret, timestamp, body));
        }

        return text.ToString();
    }

    /// <summary>Writes an audit record in the transaction of the change it records, through the audit outbox.</summary>
    public static async Task AuditAsync(StudioTransaction tx, Principal principal, string action, string targetKind, string target, IReadOnlyDictionary<string, string> details,
        DateTimeOffset at, CancellationToken ct)
    {
        var (kind, actor) = AuditActors.Of(principal);
        var entry = new AuditEntry(kind, actor, action, targetKind, target, "success", at) { Details = details };
        await using var insert = tx.Command("INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at) VALUES (@w, @entry, @at)");
        insert.Parameters.AddWithValue("w", principal.Workspace.Value);
        insert.Parameters.Add(new NpgsqlParameter("entry", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(entry, OutboxAuditor.Json) });
        insert.Parameters.AddWithValue("at", at);
        await insert.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Keeps a secret of a trigger in the transaction that names it: its name among the workspace's secrets, and its value protected.</summary>
    public static async Task WriteSecretAsync(StudioTransaction tx, ProtectedSecretStore secrets, WorkspaceId workspace, string name, string value, string description,
        DateTimeOffset at, CancellationToken ct)
    {
        await using (var command = tx.Command("""
            INSERT INTO prism_studio.secrets (workspace_id, name, description, created_by, created_at) VALUES (@w, @n, @d, 'system:triggers', @t)
            ON CONFLICT (workspace_id, name) DO NOTHING
            """))
        {
            command.Parameters.AddWithValue("w", workspace.Value);
            command.Parameters.AddWithValue("n", name);
            command.Parameters.AddWithValue("d", description);
            command.Parameters.AddWithValue("t", at);
            await command.ExecuteNonQueryAsync(ct);
        }

        await secrets.WriteAsync(tx, workspace, name, value, ct);
    }

    /// <summary>Deletes a secret of a trigger, its name and its value, in a transaction.</summary>
    public static async Task DeleteSecretAsync(StudioTransaction tx, WorkspaceId workspace, string? name, CancellationToken ct)
    {
        if (name is null)
        {
            return;
        }

        await using var delete = tx.Command("DELETE FROM prism_studio.secrets WHERE workspace_id = @w AND name = @n");
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("n", name);
        await delete.ExecuteNonQueryAsync(ct);
    }

    /// <summary>A secret's name for a trigger: a prefix, the owner's identifier and the time, within the names' rule.</summary>
    public static string SecretName(string prefix, Guid owner, DateTimeOffset at) =>
        $"{prefix}-{owner:N}-{at.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static string? Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
