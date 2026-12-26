namespace Prism.Studio.Identity.Contracts;

/// <summary>The claims of a signed-in person, as the session scheme gives them (L08, section 1).</summary>
public static class IdentityClaimTypes
{
    /// <summary>The user's identifier.</summary>
    public const string UserId = "sub";

    /// <summary>How the request is authenticated: <see cref="CredentialKinds"/>.</summary>
    public const string Credential = "prism.studio:credential";

    /// <summary>Present when the user is the deployment's operator (L08, section 2).</summary>
    public const string Operator = "prism.studio:operator";

    /// <summary>How the person signed in: <see cref="AuthenticationMethods"/>.</summary>
    public const string AuthenticationMethod = "amr";
}

/// <summary>The values of <see cref="IdentityClaimTypes.AuthenticationMethod"/>.</summary>
public static class AuthenticationMethods
{
    /// <summary>A password.</summary>
    public const string Password = "pwd";

    /// <summary>An identity provider.</summary>
    public const string External = "ext";

    /// <summary>A second factor was given.</summary>
    public const string MultiFactor = "mfa";
}

/// <summary>The values of <see cref="IdentityClaimTypes.Credential"/>.</summary>
public static class CredentialKinds
{
    /// <summary>A session cookie.</summary>
    public const string Session = "session";

    /// <summary>A provisioning token of an identity provider.</summary>
    public const string ScimToken = "scim_token";
}

/// <summary>Whether a person registering under invitation-only registration holds an invitation: the Workspaces module, which keeps the
/// invitations, answers (T4.2). Until then nobody is invited, so that invitation-only registration lets nobody in.</summary>
public interface IRegistrationInvitations
{
    /// <summary>Whether the token is a pending, unexpired invitation sent to this address.</summary>
    ValueTask<bool> IsInvitedAsync(string email, string token, CancellationToken cancellationToken);
}

/// <summary>A workspace a person belongs to, as <c>GET /me</c> lists it.</summary>
/// <param name="Id">Its identifier: the slug.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Name">Its name.</param>
/// <param name="Role">The person's role there.</param>
public sealed record UserWorkspace(string Id, string Slug, string Name, string Role);

/// <summary>The workspaces of a person, which the Workspaces module answers (T4.2). Until then a person belongs to none.</summary>
public interface IUserWorkspaces
{
    /// <summary>Whether a person may create workspaces (a deployment setting).</summary>
    bool CanCreate { get; }

    /// <summary>The workspaces the user is a member of.</summary>
    ValueTask<IReadOnlyList<UserWorkspace>> ListAsync(Guid user, CancellationToken cancellationToken);
}
