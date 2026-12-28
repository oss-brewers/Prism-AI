namespace PrismRag.Abstractions.Access;

/// <summary>The claims a credential of the platform carries.</summary>
public static class PrismRagClaimTypes
{
    /// <summary>The caller's subject, as its credential names it: a token's subject, or for a key the subject that made it.</summary>
    public const string Subject = "sub";

    /// <summary>A tenant-wide permission the caller holds, in the suite form (<c>RagPermissions</c>); one claim per permission.</summary>
    public const string Permission = "prismrag:permission";

    /// <summary>The kind of principal the caller is, as <c>PrincipalKinds</c> writes it.</summary>
    public const string PrincipalKind = "prismrag:principal_kind";

    /// <summary>A group the caller's token names; one claim per group.</summary>
    public const string Group = "prismrag:group";

    /// <summary>The workspace a credential is bound to, such as an API key's. A request with it acts in that workspace and no other.</summary>
    public const string Workspace = "prismrag:workspace";

    /// <summary>The role a credential bound to a workspace grants in it.</summary>
    public const string WorkspaceRole = "prismrag:workspace_role";

    /// <summary>The kind of credential the request carries (<c>CredentialKinds</c>).</summary>
    public const string Credential = "prismrag:credential";

    /// <summary>A scope of an API key; one claim per scope.</summary>
    public const string Scope = "prismrag:scope";

    /// <summary>A resource an API key is limited to, as <c>kind:id</c>; one claim per resource.</summary>
    public const string ResourceScope = "prismrag:resource_scope";

    /// <summary>The id of the API key or embed token the request carries.</summary>
    public const string CredentialId = "prismrag:credential_id";

    /// <summary>Present, with the value <c>true</c>, when the user administers the platform.</summary>
    public const string PlatformAdmin = "prismrag:platform_admin";
}

/// <summary>The request header in which a caller names the workspace it acts in.</summary>
public static class WorkspaceHeaders
{
    /// <summary>The header's name.</summary>
    public const string TenantId = "X-Workspace-Id";
}

/// <summary>The kinds of credential a request can carry, as <see cref="PrismRagClaimTypes.Credential"/> names them.</summary>
public static class CredentialKinds
{
    /// <summary>An access token of a configured issuer (L09, section 1).</summary>
    public const string Token = "token";

    /// <summary>An API key.</summary>
    public const string ApiKey = "api_key";
}
