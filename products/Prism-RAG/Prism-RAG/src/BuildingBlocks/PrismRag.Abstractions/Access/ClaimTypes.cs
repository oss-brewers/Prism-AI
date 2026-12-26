namespace PrismRag.Abstractions.Access;

/// <summary>The claims a credential of the platform carries.</summary>
public static class PrismRagClaimTypes
{
    /// <summary>The user's id.</summary>
    public const string UserId = "sub";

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

    /// <summary>The resource an embed token opens, as <c>kind:id</c>.</summary>
    public const string EmbedResource = "prismrag:embed_resource";

    /// <summary>
    /// How a session's user proved who they are (RFC 8176), one claim per method: <c>pwd</c> for a password,
    /// <c>ext</c> for an external provider, and <c>mfa</c> once a second factor was given too (FR-ID-005).
    /// </summary>
    public const string AuthenticationMethod = "amr";
}

/// <summary>The values of <see cref="PrismRagClaimTypes.AuthenticationMethod"/>.</summary>
public static class AuthenticationMethods
{
    /// <summary>A password.</summary>
    public const string Password = "pwd";

    /// <summary>An external identity provider.</summary>
    public const string External = "ext";

    /// <summary>A second factor: an authenticator app's code, a recovery code or a passkey.</summary>
    public const string MultiFactor = "mfa";
}

/// <summary>The request header in which a caller names the workspace it acts in.</summary>
public static class WorkspaceHeaders
{
    /// <summary>The header's name.</summary>
    public const string WorkspaceId = "X-Workspace-Id";
}

/// <summary>The kinds of credential a request can carry, as <see cref="PrismRagClaimTypes.Credential"/> names them.</summary>
public static class CredentialKinds
{
    /// <summary>A browser session.</summary>
    public const string Session = "session";

    /// <summary>An API key.</summary>
    public const string ApiKey = "api_key";

    /// <summary>An embed token.</summary>
    public const string EmbedToken = "embed_token";

    /// <summary>An identity provider's provisioning token, which opens the SCIM endpoints only (FR-ID-007).</summary>
    public const string ScimToken = "scim_token";
}
