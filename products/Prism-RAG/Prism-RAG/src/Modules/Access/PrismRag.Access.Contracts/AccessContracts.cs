using System.Diagnostics.CodeAnalysis;

namespace PrismRag.Access.Contracts;

/// <summary>
/// The kinds of resource that take explicit grants (L09, section 3): the knowledge side's shareable resources. Templates
/// and skills take grants once their store exists (C4.2, C4.6).
/// </summary>
public static class GrantableResources
{
    /// <summary>A dataset.</summary>
    public const string Dataset = "dataset";

    /// <summary>A memory.</summary>
    public const string Memory = "memory";

    /// <summary>Every kind that takes grants.</summary>
    public static IReadOnlyList<string> All { get; } = [Dataset, Memory];

    /// <summary>Whether a kind takes grants.</summary>
    public static bool Takes(string kind) => All.Contains(kind, StringComparer.Ordinal);
}

/// <summary>A grant of a role on a resource, as the API shows it.</summary>
/// <param name="Id">The grant's id.</param>
/// <param name="ResourceKind">The kind of resource.</param>
/// <param name="ResourceId">The resource's id.</param>
/// <param name="PrincipalKind"><c>user</c> or <c>group</c>.</param>
/// <param name="PrincipalId">The user's or the group's id.</param>
/// <param name="Role"><c>viewer</c>, <c>editor</c> or <c>admin</c>.</param>
/// <param name="CreatedAt">When it was granted.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantDto(Guid Id, string ResourceKind, string ResourceId, string PrincipalKind, string PrincipalId, string Role, DateTimeOffset CreatedAt);

/// <summary>A grant to make, or to change when the principal holds one on the resource already.</summary>
/// <param name="PrincipalKind"><c>user</c> or <c>group</c>.</param>
/// <param name="PrincipalId">The user's or the group's id.</param>
/// <param name="Role"><c>viewer</c>, <c>editor</c> or <c>admin</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantRequest(string PrincipalKind, string PrincipalId, string Role);

/// <summary>An API key, without its secret.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Prefix">The part of the key that is shown, to tell keys apart.</param>
/// <param name="Scopes">What it may do.</param>
/// <param name="ResourceScope">The resources it is limited to, as <c>kind:id</c>; null for every resource its scopes reach.</param>
/// <param name="Role">The role it acts with in its tenant: its creator's when it was made.</param>
/// <param name="ExpiresAt">When it expires, if it does.</param>
/// <param name="LastUsedAt">When it was last used, to the minute.</param>
/// <param name="RevokedAt">When it was revoked, if it was.</param>
/// <param name="CreatedAt">When it was made.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ApiKeyResponse(Guid Id, string Name, string Prefix, IReadOnlyList<string> Scopes, IReadOnlyList<string>? ResourceScope, string Role, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt, DateTimeOffset CreatedAt);

/// <summary>A key to make.</summary>
/// <param name="Name">Its name, at most 100 characters.</param>
/// <param name="Scopes">What it may do: <c>datasets:read</c>, <c>datasets:write</c> or <c>admin</c>.</param>
/// <param name="ExpiresAt">When it expires; never when not given.</param>
/// <param name="ResourceScope">The resources it is limited to, as <c>kind:id</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CreateApiKeyRequest(string Name, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresAt = null, IReadOnlyList<string>? ResourceScope = null);

/// <summary>A key just made: the one time its secret is shown.</summary>
/// <param name="Key">The key.</param>
/// <param name="Secret">The whole key, which the caller sends as <c>Authorization: Bearer</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CreatedApiKeyResponse(ApiKeyResponse Key, string Secret);

/// <summary>The stable codes of the Access module's errors (L09, sections 1 to 3).</summary>
public static class AccessErrorCodes
{
    /// <summary>A request needs a credential and carries none.</summary>
    public const string CredentialRequired = "access.credential_required";

    /// <summary>A token names no tenant.</summary>
    public const string TenantMissing = "access.tenant_missing";

    /// <summary>A token names no subject.</summary>
    public const string SubjectMissing = "access.subject_missing";

    /// <summary>The tenant the credential names is suspended.</summary>
    public const string TenantSuspended = "access.tenant_suspended";

    /// <summary>The tenant the credential names is being erased (C6.5): its requests are refused with 410.</summary>
    public const string TenantErasing = "access.tenant_erasing";

    /// <summary>A token is not valid: its signature, issuer, audience or lifetime.</summary>
    public const string TokenInvalid = "access.token_invalid";

    /// <summary>An API key is not valid.</summary>
    public const string KeyInvalid = "access.key_invalid";

    /// <summary>An API key was revoked.</summary>
    public const string KeyRevoked = "access.key_revoked";

    /// <summary>An API key has expired.</summary>
    public const string KeyExpired = "access.key_expired";

    /// <summary>Keys are managed with a token, not with a key.</summary>
    public const string TokenRequired = "access.token_required";

    /// <summary>A grant or a key does not exist.</summary>
    public const string NotFound = "access.not_found";
}
