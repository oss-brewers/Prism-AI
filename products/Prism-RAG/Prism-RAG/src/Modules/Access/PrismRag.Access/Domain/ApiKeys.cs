using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Domain;

/// <summary>
/// The secret of an API key (L09, section 2), <c>prk_&lt;prefix&gt;_&lt;secret&gt;</c>: a 12-character prefix that locates the
/// key's row, and a 43-character secret (32 random bytes, base64url). Only the SHA-256 of the whole value is kept. A key
/// of the older form <c>prismrag_&lt;8 characters&gt;_&lt;secret&gt;</c>, whose kept hash is of the secret alone, is still
/// read for one major version.
/// </summary>
internal sealed partial record ApiKeySecret(string Prefix, string Secret, bool Older = false)
{
    /// <summary>The scheme of the keys made now.</summary>
    public const string Scheme = "prk";

    /// <summary>The scheme of the keys made before C6.2.</summary>
    public const string OlderScheme = "prismrag";

    public const int PrefixLength = 12;

    public const int OlderPrefixLength = 8;

    public const int SecretLength = 43;

    // Letters and digits: 62 to the 12th prefixes, so that a repeat among a deployment's keys is not to be expected.
    private const string PrefixAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>The whole key, as the caller sends it.</summary>
    public string Value => $"{(Older ? OlderScheme : Scheme)}_{Prefix}_{Secret}";

    /// <summary>The SHA-256 of the whole value, as hex: what the database keeps (of the secret alone for a key of the older form).</summary>
    public string Hash => HashOf(Older ? Secret : Value);

    /// <summary>A new key from the cryptographic random number generator.</summary>
    public static ApiKeySecret New() =>
        new(RandomNumberGenerator.GetString(PrefixAlphabet, PrefixLength), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    /// <summary>Whether the text has the form of a key, of either form, so that it goes to the key scheme.</summary>
    public static bool LooksLikeKey(string? text) =>
        text is not null && (text.StartsWith(Scheme + "_", StringComparison.Ordinal) || text.StartsWith(OlderScheme + "_", StringComparison.Ordinal));

    /// <summary>Reads a key; null when the text is not one.</summary>
    public static ApiKeySecret? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var match = Format().Match(text);
        if (match.Success)
        {
            return new ApiKeySecret(match.Groups["prefix"].Value, match.Groups["secret"].Value);
        }

        match = OlderFormat().Match(text);
        return match.Success ? new ApiKeySecret(match.Groups["prefix"].Value, match.Groups["secret"].Value, Older: true) : null;
    }

    /// <summary>The SHA-256 of a text, as hex.</summary>
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Whether the secret is the one whose hash is kept, compared in constant time.</summary>
    public bool Matches(string storedHash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash), Encoding.ASCII.GetBytes(storedHash ?? string.Empty));

    /// <summary>The key without its secret, for logs.</summary>
    public override string ToString() => $"{(Older ? OlderScheme : Scheme)}_{Prefix}_…";

    [GeneratedRegex(@"^prk_(?<prefix>[A-Za-z0-9]{12})_(?<secret>[A-Za-z0-9_-]{43})$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    [GeneratedRegex(@"^prismrag_(?<prefix>[A-Za-z0-9]{8})_(?<secret>[A-Za-z0-9_-]{43})$", RegexOptions.CultureInvariant)]
    private static partial Regex OlderFormat();
}

/// <summary>
/// The scopes a key may carry (design document 07, section 3): what it may do, whatever its owner's role allows.
/// A <c>write</c> scope implies the <c>read</c> scope of its area.
/// </summary>
internal static class Scopes
{
    public const string DatasetsRead = "datasets:read";
    public const string DatasetsWrite = "datasets:write";

    /// <summary>Reading, searching and writing to memories, the scope the platform gave agents; permissions replace scopes in C6.2.</summary>
    public const string AgentsRun = "agents:run";
    public const string Admin = "admin";

    /// <summary>Every scope there is. <c>chat:use</c> went with the chat assistants (C3.3).</summary>
    public static IReadOnlyList<string> All { get; } = [DatasetsRead, DatasetsWrite, AgentsRun, Admin];

    /// <summary>The scopes that give a key the permissions asked for (L10, section 5: a key is made with permissions).</summary>
    public static string[] For(IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var scopes = new List<string>();
        if (permissions.Contains(RagPermissions.KnowledgeRead))
        {
            scopes.Add(DatasetsRead);
        }

        if (permissions.Contains(RagPermissions.KnowledgeWrite) || permissions.Contains(RagPermissions.KnowledgeCreate))
        {
            scopes.Add(DatasetsWrite);
            scopes.Add(AgentsRun);
        }

        if (permissions.Contains(RagPermissions.AdminManage))
        {
            scopes.Add(Admin);
        }

        return [.. scopes.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The permissions a key's scopes reach, within the role it acts with: what <c>GET /whoami</c> shows for it.</summary>
    public static IReadOnlySet<string> PermissionsOf(IEnumerable<string> scopes, WorkspaceRole role)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var held = scopes as IReadOnlyCollection<string> ?? [.. scopes];
        var reached = new HashSet<string>(StringComparer.Ordinal);
        if (held.Contains(Admin, StringComparer.Ordinal))
        {
            reached.UnionWith(RagPermissions.All);
        }

        if (held.Contains(DatasetsWrite, StringComparer.Ordinal))
        {
            reached.UnionWith([RagPermissions.KnowledgeRead, RagPermissions.KnowledgeCreate, RagPermissions.KnowledgeWrite]);
        }

        if (held.Contains(DatasetsRead, StringComparer.Ordinal) || held.Contains(AgentsRun, StringComparer.Ordinal))
        {
            reached.Add(RagPermissions.KnowledgeRead);
        }

        reached.IntersectWith(RagPermissions.Of(role));
        return reached.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>Whether the scopes held grant the one required: it is held, or it is a read whose write is held.</summary>
    public static bool Grants(IEnumerable<string> held, string required)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentException.ThrowIfNullOrWhiteSpace(required);
        var scopes = held as IReadOnlyCollection<string> ?? [.. held];
        return scopes.Contains(required, StringComparer.Ordinal)
            || (required.EndsWith(":read", StringComparison.Ordinal) && scopes.Contains(string.Concat(required.AsSpan(0, required.Length - "read".Length), "write"), StringComparer.Ordinal));
    }
}

/// <summary>
/// An API key of a tenant (L09, section 2; FR-ID-030): who made it (a subject), a name, the prefix and the hash of its
/// secret, its scopes and optional resource scope, the role it acts with (its creator's when it was made, never more), an
/// optional expiry, and when it was last used or revoked. Taken from the platform's Identity module (C3.4).
/// </summary>
internal sealed class ApiKey
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 100;

    /// <summary>How seldom the last use is written: at most once a minute, so that a busy key does not write on every request.</summary>
    public static readonly TimeSpan LastUseInterval = TimeSpan.FromMinutes(1);

    public ApiKey(Guid id, TenantId tenantId, string createdBy, string name, ApiKeySecret secret, string[] scopes, string[]? resourceScope, WorkspaceRole role, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(secret);
        Id = id;
        TenantId = tenantId;
        CreatedBy = createdBy;
        Name = name;
        Prefix = secret.Prefix;
        KeyHash = secret.Hash;
        Scopes = scopes;
        ResourceScope = resourceScope;
        Role = role;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
    }

    private ApiKey()
    {
        Name = Prefix = KeyHash = CreatedBy = string.Empty;
        Scopes = [];
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    /// <summary>The subject who made the key; the key acts with that subject, within its scopes and role.</summary>
    public string CreatedBy { get; private set; }

    public string Name { get; private set; }

    public string Prefix { get; private set; }

    /// <summary>The SHA-256 of the secret, as hex.</summary>
    public string KeyHash { get; private set; }

    public string[] Scopes { get; private set; }

    /// <summary>The resources the key is limited to, as <c>kind:id</c>; null for every resource its scopes reach.</summary>
    public string[]? ResourceScope { get; private set; }

    /// <summary>The role the key acts with in its tenant, never more: its creator's when it was made.</summary>
    public WorkspaceRole Role { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? LastUsedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsRevoked => RevokedAt is not null;

    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } end && now >= end;

    /// <summary>Whether the key can be used now: neither revoked nor expired.</summary>
    public bool IsUsable(DateTimeOffset now) => !IsRevoked && !IsExpired(now);

    /// <summary>Whether a use now is to be written down: the first, or the first for a minute.</summary>
    public bool IsUseToRecord(DateTimeOffset now) => LastUsedAt is not { } last || now - last >= LastUseInterval;

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}
