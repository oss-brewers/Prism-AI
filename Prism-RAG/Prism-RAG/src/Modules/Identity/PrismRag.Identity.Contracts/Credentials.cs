using System.Security.Claims;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

/// <summary>A request to create an API key in the current workspace.</summary>
/// <param name="Name">A name to tell the key by.</param>
/// <param name="Scopes">What the key may do: <c>datasets:read</c>, <c>datasets:write</c>, <c>chat:use</c>, <c>agents:run</c>, <c>admin</c>.</param>
/// <param name="ExpiresAt">When the key stops working; never when null.</param>
/// <param name="ResourceScope">The resources the key is limited to, as <c>kind:id</c>; every resource its scopes reach when null.</param>
public sealed record CreateApiKeyRequest(string Name, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresAt = null, IReadOnlyList<string>? ResourceScope = null);

/// <summary>An API key as its owner sees it, without its secret.</summary>
/// <param name="Id">The key's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Prefix">The first part of the key, by which it is recognised.</param>
/// <param name="Scopes">What it may do.</param>
/// <param name="ResourceScope">The resources it is limited to, if any.</param>
/// <param name="ExpiresAt">When it stops working, if ever.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="LastUsedAt">When it was last used, to the minute.</param>
/// <param name="RevokedAt">When it was revoked, if it was.</param>
public sealed record ApiKeyResponse(Guid Id, string Name, string Prefix, IReadOnlyList<string> Scopes, IReadOnlyList<string>? ResourceScope, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>A key just created: the only time its secret is shown.</summary>
/// <param name="Key">The key.</param>
/// <param name="Secret">The whole key, <c>prismrag_&lt;prefix&gt;_&lt;secret&gt;</c>, to send as <c>Authorization: Bearer</c>. It cannot be shown again.</param>
public sealed record CreatedApiKeyResponse(ApiKeyResponse Key, string Secret);

/// <summary>A request to issue an embed token for one published resource.</summary>
/// <param name="ResourceKind">The kind of resource: <c>assistant</c>, <c>agent</c> or <c>search_app</c>.</param>
/// <param name="ResourceId">The resource's id.</param>
/// <param name="AllowedOrigins">The origins of the pages that may embed it, such as <c>https://example.com</c>.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
public sealed record IssueEmbedTokenRequest(string ResourceKind, string ResourceId, IReadOnlyList<string> AllowedOrigins, DateTimeOffset ExpiresAt);

/// <summary>An embed token just issued: the only time it is shown.</summary>
/// <param name="Id">The token's id, to revoke it by.</param>
/// <param name="Token">The token, to send as <c>Authorization: Bearer</c> to <c>/api/v1/public/*</c>.</param>
/// <param name="ExpiresAt">When it stops working.</param>
public sealed record IssuedEmbedTokenResponse(Guid Id, string Token, DateTimeOffset ExpiresAt);

/// <summary>The resource an embed token opens, read from a request it authenticated.</summary>
/// <param name="Workspace">The resource's workspace.</param>
/// <param name="ResourceKind">The kind of resource.</param>
/// <param name="ResourceId">The resource's id.</param>
public sealed record EmbedGrant(WorkspaceId Workspace, string ResourceKind, string ResourceId)
{
    /// <summary>The grant of a request an embed token authenticated; null for any other request.</summary>
    public static EmbedGrant? Of(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var resource = principal.FindFirst(PrismRagClaimTypes.EmbedResource)?.Value;
        var separator = resource?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return principal.FindFirst(PrismRagClaimTypes.Credential)?.Value == CredentialKinds.EmbedToken && separator > 0
            && WorkspaceId.TryParse(principal.FindFirst(PrismRagClaimTypes.Workspace)?.Value, out var workspace)
            ? new EmbedGrant(workspace, resource![..separator], resource[(separator + 1)..])
            {
                TokenId = Guid.TryParse(principal.FindFirst(PrismRagClaimTypes.CredentialId)?.Value, out var token) ? token : null,
            }
            : null;
    }

    /// <summary>The id of the token, which keeps the sessions its visitors start apart from others'.</summary>
    public Guid? TokenId { get; init; }

    /// <summary>Whether the grant opens the given resource, and no other.</summary>
    public bool Opens(string resourceKind, string resourceId) =>
        string.Equals(ResourceKind, resourceKind, StringComparison.Ordinal) && string.Equals(ResourceId, resourceId, StringComparison.Ordinal);
}

/// <summary>
/// The datasets a published resource answers from, for the routes an embed token opens on them, such as the images of their
/// documents (WP-5.5). The module that owns a kind of resource implements it for that kind.
/// </summary>
public interface IEmbedResourceDatasets
{
    /// <summary>The kind of resource, as an embed token names it: <c>assistant</c>, <c>agent</c> or <c>search_app</c>.</summary>
    string ResourceKind { get; }

    /// <summary>The datasets of the resource, in the current workspace; none when it does not exist.</summary>
    Task<IReadOnlyList<DatasetId>> DatasetsAsync(string resourceId, CancellationToken cancellationToken);
}

/// <summary>
/// Issues and revokes the embed tokens of a resource for the module that owns it (WP-6.11), which checks first that the
/// resource is published and that the caller may edit it.
/// </summary>
public interface IEmbedTokens
{
    /// <summary>The origins a usable token admits, for the frame-ancestors of the public page it opens; null for a token that is not usable.</summary>
    Task<IReadOnlyList<string>?> OriginsAsync(string token, CancellationToken cancellationToken);

    /// <summary>Issues a token for one resource of the workspace; editors and above may.</summary>
    Task<Result<IssuedEmbedTokenResponse>> IssueAsync(UserId user, WorkspaceId workspace, IssueEmbedTokenRequest request, CancellationToken cancellationToken);

    /// <summary>Revokes a token of the workspace that opens the resource named; false when it has none such.</summary>
    Task<Result<bool>> RevokeAsync(UserId user, WorkspaceId workspace, string resourceKind, string resourceId, Guid token, CancellationToken cancellationToken);
}

/// <summary>The stable codes of the credential errors.</summary>
public static class CredentialErrorCodes
{
    /// <summary>The key is malformed, unknown, or its secret is wrong; or its owner is no longer a member.</summary>
    public const string KeyInvalid = "auth.key_invalid";

    /// <summary>The key was revoked.</summary>
    public const string KeyRevoked = "auth.key_revoked";

    /// <summary>The key has expired.</summary>
    public const string KeyExpired = "auth.key_expired";

    /// <summary>The embed token is malformed, tampered with, unknown, revoked, expired, or used from an origin it does not allow.</summary>
    public const string EmbedTokenInvalid = "auth.embed_token_invalid";

    /// <summary>API keys are managed from a signed-in session, not with a key.</summary>
    public const string SessionRequired = "auth.session_required";

    /// <summary>The caller has no key with this id.</summary>
    public const string KeyNotFound = "api_key.not_found";

    /// <summary>The caller has no embed token with this id.</summary>
    public const string EmbedTokenNotFound = "embed_token.not_found";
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
