using System.Security.Claims;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

/// <summary>
/// The workspace the current request or job acts in (design document 02, section 7). It is set once, from the
/// credential of a request or the envelope of a job, and everything below reads it from here; no repository
/// takes a workspace as a parameter.
/// </summary>
public interface IWorkspaceContext
{
    /// <summary>The current workspace, or null outside any workspace scope.</summary>
    WorkspaceId? Current { get; }

    /// <summary>The user on whose behalf the work is done, or null for the platform's own work.</summary>
    UserId? User { get; }

    /// <summary>The user's role in the current workspace, or null when there is no user or no workspace.</summary>
    WorkspaceRole? Role { get; }

    /// <summary>Whether the work runs in an explicit, audited system scope, which may cross workspaces.</summary>
    bool IsSystem { get; }
}

/// <summary>Looks up a user's role in a workspace. The Identity module implements it.</summary>
public interface IWorkspaceMembership
{
    /// <summary>The user's role in the workspace, or null when the user is not a member.</summary>
    Task<WorkspaceRole?> RoleOfAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>The claims a credential of the platform carries.</summary>
public static class PrismRagClaimTypes
{
    /// <summary>The user's id.</summary>
    public const string UserId = "sub";

    /// <summary>The workspace a credential is bound to, such as an API key's. A request with it acts in that workspace and no other.</summary>
    public const string Workspace = "prismrag:workspace";

    /// <summary>The role a credential bound to a workspace grants in it.</summary>
    public const string WorkspaceRole = "prismrag:workspace_role";

    /// <summary>The kind of credential the request carries (<see cref="CredentialKinds"/>).</summary>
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

/// <summary>
/// What a workspace asks of a member beyond the membership, before the member acts in it, such as a second factor
/// (FR-ID-005). The Identity module implements it; workspace resolution and the permission service ask it.
/// </summary>
public interface IWorkspaceAccessPolicy
{
    /// <summary>
    /// Null when the principal, a member, may act in the workspace; otherwise the error that refuses it, such as
    /// <see cref="WorkspaceErrorCodes.MfaRequired"/>.
    /// </summary>
    ValueTask<Error?> CheckAsync(ClaimsPrincipal principal, UserId user, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>The request header in which a caller names the workspace it acts in.</summary>
public static class WorkspaceHeaders
{
    /// <summary>The header's name.</summary>
    public const string WorkspaceId = "X-Workspace-Id";
}
