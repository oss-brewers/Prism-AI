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
/// <param name="PrincipalId">The user's subject or the group's name, as the identity provider's tokens name them.</param>
/// <param name="Role"><c>viewer</c>, <c>editor</c> or <c>admin</c>.</param>
/// <param name="CreatedAt">When it was granted.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantDto(Guid Id, string ResourceKind, string ResourceId, string PrincipalKind, string PrincipalId, string Role, DateTimeOffset CreatedAt)
{
    /// <summary>The principal as L09 writes it: <c>user:&lt;subject&gt;</c> or <c>group:&lt;group&gt;</c>.</summary>
    public string? Principal { get; init; }
}

/// <summary>A grant to make, or to change when the principal holds one on the resource already.</summary>
/// <param name="PrincipalKind"><c>user</c> or <c>group</c>.</param>
/// <param name="PrincipalId">The user's subject or the group's name.</param>
/// <param name="Role"><c>reader</c>, <c>editor</c> or <c>owner</c> (or the older <c>viewer</c>, <c>editor</c> or <c>admin</c>).</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantRequest(string PrincipalKind, string PrincipalId, string Role);

/// <summary>A resource that takes grants, by its kind and id.</summary>
/// <param name="Kind"><c>dataset</c> or <c>memory</c>.</param>
/// <param name="Id">The resource's id.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GrantResource(string Kind, string Id);

/// <summary>The body of <c>PUT /grants</c> (L10, section 5): a role on a resource for a principal; granting again changes the role.</summary>
/// <param name="Resource">The resource.</param>
/// <param name="Principal"><c>user:&lt;subject&gt;</c> or <c>group:&lt;group&gt;</c>, as the identity provider's tokens name them.</param>
/// <param name="Role"><c>reader</c>, <c>editor</c> or <c>owner</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GrantRequest(GrantResource Resource, string Principal, string Role);

/// <summary>The caller as Prism-RAG sees it (<c>GET /whoami</c>; L10, section 5).</summary>
/// <param name="Tenant">The tenant the credential acts in.</param>
/// <param name="Kind"><c>user</c>, <c>app</c>, <c>key</c> or <c>service</c>.</param>
/// <param name="Subject">The subject, as the credential names it; for a key, the subject that made it.</param>
/// <param name="Groups">The groups the credential names.</param>
/// <param name="Permissions">The tenant-wide permissions held, in the suite form <c>rag.&lt;resource&gt;.&lt;action&gt;</c>.</param>
/// <param name="DatasetScope">The datasets a key is limited to; null for every dataset.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WhoAmIResponse(string Tenant, string Kind, string Subject, IReadOnlyList<string> Groups, IReadOnlyList<string> Permissions, IReadOnlyList<string>? DatasetScope);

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
public sealed record ApiKeyResponse(Guid Id, string Name, string Prefix, IReadOnlyList<string> Scopes, IReadOnlyList<string>? ResourceScope, string Role, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt, DateTimeOffset CreatedAt)
{
    /// <summary>The tenant-wide permissions the key reaches, in the suite form.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>The subject who made the key.</summary>
    public string? CreatedBy { get; init; }
}

/// <summary>A key to make (L10, section 5): with permissions, or with the older scopes; one of the two.</summary>
/// <param name="Name">Its name, at most 100 characters.</param>
/// <param name="Scopes">The older form of what it may do: <c>datasets:read</c>, <c>datasets:write</c>, <c>agents:run</c> or <c>admin</c>.</param>
/// <param name="ExpiresAt">When it expires; never when not given.</param>
/// <param name="ResourceScope">The resources it is limited to, as <c>kind:id</c>.</param>
/// <param name="Permissions">What it may do, as tenant-wide permissions in either form (<c>rag.knowledge.read</c> or <c>knowledge.read_all</c>).</param>
/// <param name="DatasetScope">The datasets it is limited to.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CreateApiKeyRequest(string Name, IReadOnlyList<string>? Scopes = null, DateTimeOffset? ExpiresAt = null, IReadOnlyList<string>? ResourceScope = null, IReadOnlyList<string>? Permissions = null, IReadOnlyList<string>? DatasetScope = null);

/// <summary>A key just made: the one time its secret is shown.</summary>
/// <param name="Key">The key.</param>
/// <param name="Secret">The whole key, <c>prk_…</c>, which the caller sends as <c>Authorization: Bearer</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CreatedApiKeyResponse(ApiKeyResponse Key, string Secret)
{
    /// <summary>The whole key, as L10 names it; the same as <see cref="Secret"/>.</summary>
    public string Value => Secret;
}

/// <summary>The first key of a tenant, as <c>prism-rag admin bootstrap</c> made it against the database.</summary>
/// <param name="Id">The key's id.</param>
/// <param name="Tenant">Its tenant.</param>
/// <param name="Prefix">Its prefix, which <c>GET /api-keys</c> shows.</param>
/// <param name="Value">The whole key, <c>prk_…</c>: shown this once, and kept nowhere.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record BootstrappedKey(Guid Id, string Tenant, string Prefix, string Value);

/// <summary>The stable codes of the Access module's errors (L09, sections 1 to 3).</summary>
public static class AccessErrorCodes
{
    /// <summary>A request needs a credential and carries none.</summary>
    public const string CredentialRequired = "access.credential_required";

    /// <summary>A token names no tenant.</summary>
    public const string TenantMissing = "access.tenant_missing";

    /// <summary>A token names no subject.</summary>
    public const string SubjectMissing = "access.subject_missing";

    /// <summary>The tenant the credential names is not one the deployment knows, and only known tenants are admitted.</summary>
    public const string TenantUnknown = "access.tenant_unknown";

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
