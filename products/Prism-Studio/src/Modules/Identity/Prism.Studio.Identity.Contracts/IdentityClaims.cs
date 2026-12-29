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

/// <summary>A person as other modules show them.</summary>
/// <param name="Id">The user.</param>
/// <param name="Name">Their name.</param>
/// <param name="Email">Their address.</param>
public sealed record DirectoryPerson(Guid Id, string Name, string Email);

/// <summary>The people of the deployment, as the Identity module knows them, for the modules that show a person by id (T4.2).</summary>
public interface IUserDirectory
{
    /// <summary>The people among the ids given who exist and are not deleted.</summary>
    ValueTask<IReadOnlyDictionary<Guid, DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken);

    /// <summary>The person with an address, if any.</summary>
    ValueTask<DirectoryPerson?> FindByEmailAsync(string email, CancellationToken cancellationToken);
}

/// <summary>Tells a person by email that something waits for them in a workspace's inbox (T11.2): the workspace, a title without the request's
/// content, and a link to the inbox; in the person's own language.</summary>
public interface IInboxMail
{
    /// <summary>Sends it to the person, if they are active and the deployment sends email; false when nothing was sent.</summary>
    Task<bool> SendAsync(Guid user, string workspaceName, string title, string inboxPath, CancellationToken cancellationToken);
}

/// <summary>Sends the email of an invitation to a workspace, in the inviter's language, with the link that accepts it (T4.2).</summary>
public interface IInvitationMail
{
    /// <summary>Sends it; nothing when the deployment sends no email.</summary>
    Task SendAsync(string email, string workspaceName, string role, string token, int days, CancellationToken cancellationToken);
}
