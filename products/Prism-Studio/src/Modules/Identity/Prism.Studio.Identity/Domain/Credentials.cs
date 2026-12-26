using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Domain;

/// <summary>
/// The secret of an API key, <c>prismrag_&lt;prefix&gt;_&lt;secret&gt;</c>: an 8-character prefix that locates the key's
/// row, and a 43-character secret (32 random bytes, base64url) of which only the SHA-256 is kept.
/// </summary>
internal sealed partial record ApiKeySecret(string Prefix, string Secret)
{
    public const string Scheme = "prismrag";

    public const int PrefixLength = 8;

    public const int SecretLength = 43;

    // Letters and digits: 62 to the 8th prefixes, so that 100,000 keys meet a repeat about once in 40,000 runs.
    private const string PrefixAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>The whole key, as the caller sends it.</summary>
    public string Value => $"{Scheme}_{Prefix}_{Secret}";

    /// <summary>The SHA-256 of the secret, as hex: what the database keeps.</summary>
    public string Hash => HashOf(Secret);

    /// <summary>A new key from the cryptographic random number generator.</summary>
    public static ApiKeySecret New() =>
        new(RandomNumberGenerator.GetString(PrefixAlphabet, PrefixLength), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    /// <summary>Reads a key; null when the text is not one.</summary>
    public static ApiKeySecret? Parse(string? text)
    {
        var match = text is null ? null : Format().Match(text);
        return match is { Success: true } ? new ApiKeySecret(match.Groups["prefix"].Value, match.Groups["secret"].Value) : null;
    }

    /// <summary>The SHA-256 of a secret, as hex.</summary>
    public static string HashOf(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>Whether the secret is the one whose hash is kept, compared in constant time.</summary>
    public bool Matches(string storedHash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash), Encoding.ASCII.GetBytes(storedHash ?? string.Empty));

    /// <summary>The key without its secret, for logs.</summary>
    public override string ToString() => $"{Scheme}_{Prefix}_…";

    [GeneratedRegex(@"^prismrag_(?<prefix>[A-Za-z0-9]{8})_(?<secret>[A-Za-z0-9_-]{43})$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}

/// <summary>
/// The scopes a key may carry (design document 07, section 3): what it may do, whatever its owner's role allows.
/// A <c>write</c> scope implies the <c>read</c> scope of its area.
/// </summary>
internal static class Scopes
{
    public const string DatasetsRead = "datasets:read";
    public const string DatasetsWrite = "datasets:write";
    public const string ChatUse = "chat:use";
    public const string AgentsRun = "agents:run";
    public const string Admin = "admin";

    /// <summary>Every scope there is.</summary>
    public static IReadOnlyList<string> All { get; } = [DatasetsRead, DatasetsWrite, ChatUse, AgentsRun, Admin];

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
/// An API key of a user in a workspace (FR-ID-030): a name, the prefix and the hash of its secret, its scopes and
/// optional resource scope, an optional expiry, and when it was last used or revoked.
/// </summary>
internal sealed class ApiKey
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 100;

    /// <summary>How seldom the last use is written: at most once a minute, so that a busy key does not write on every request.</summary>
    public static readonly TimeSpan LastUseInterval = TimeSpan.FromMinutes(1);

    public ApiKey(Guid id, WorkspaceId workspaceId, UserId userId, string name, ApiKeySecret secret, string[] scopes, string[]? resourceScope, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(secret);
        Id = id;
        WorkspaceId = workspaceId;
        UserId = userId;
        Name = name;
        Prefix = secret.Prefix;
        KeyHash = secret.Hash;
        Scopes = scopes;
        ResourceScope = resourceScope;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
    }

    private ApiKey()
    {
        Name = Prefix = KeyHash = string.Empty;
        Scopes = [];
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The user the key acts for; it acts with the user's role in the workspace, never more.</summary>
    public UserId UserId { get; private set; }

    public string Name { get; private set; }

    public string Prefix { get; private set; }

    /// <summary>The SHA-256 of the secret, as hex.</summary>
    public string KeyHash { get; private set; }

    public string[] Scopes { get; private set; }

    /// <summary>The resources the key is limited to, as <c>kind:id</c>; null for every resource its scopes reach.</summary>
    public string[]? ResourceScope { get; private set; }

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

/// <summary>
/// An embed token (FR-ID-031): a signed, expiring token for exactly one published resource, accepted only by the
/// public embed endpoints and only from its allowed origins. Only its hash is kept.
/// </summary>
internal sealed class EmbedToken
{
    public EmbedToken(Guid id, WorkspaceId workspaceId, string resourceKind, string resourceId, string tokenHash, string[] allowedOrigins, DateTimeOffset expiresAt, UserId createdBy, DateTimeOffset createdAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        ResourceKind = resourceKind;
        ResourceId = resourceId;
        TokenHash = tokenHash;
        AllowedOrigins = allowedOrigins;
        ExpiresAt = expiresAt;
        CreatedBy = createdBy;
        CreatedAt = createdAt;
    }

    private EmbedToken()
    {
        ResourceKind = ResourceId = TokenHash = string.Empty;
        AllowedOrigins = [];
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The kind of resource: <c>assistant</c>, <c>agent</c> or <c>search_app</c>.</summary>
    public string ResourceKind { get; private set; }

    public string ResourceId { get; private set; }

    /// <summary>The SHA-256 of the whole token, as hex.</summary>
    public string TokenHash { get; private set; }

    /// <summary>The origins a page that embeds the resource may have, such as <c>https://example.com</c>.</summary>
    public string[] AllowedOrigins { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsUsable(DateTimeOffset now) => RevokedAt is null && now < ExpiresAt;

    /// <summary>Whether a request from the origin may use the token: the origin must be one of the allowed, exactly.</summary>
    public bool Admits(string? origin) => origin is { Length: > 0 } && AllowedOrigins.Contains(origin.TrimEnd('/'), StringComparer.OrdinalIgnoreCase);

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}
