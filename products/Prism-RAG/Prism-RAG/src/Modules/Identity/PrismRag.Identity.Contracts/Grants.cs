using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

/// <summary>A resource by its kind and id, such as the dataset whose grants decide for one of its documents.</summary>
/// <param name="Kind">The kind of resource, such as <c>dataset</c>.</param>
/// <param name="Id">Its id.</param>
public readonly record struct ResourceKey(string Kind, string Id);

/// <summary>
/// The kinds of resource that take explicit grants (FR-ID-024; design document 07, section 3.1): the shareable resources,
/// each with the route value that names it.
/// </summary>
public static class GrantableResources
{
    /// <summary>A dataset.</summary>
    public const string Dataset = "dataset";

    /// <summary>An agent.</summary>
    public const string Agent = "agent";

    /// <summary>An ingestion pipeline.</summary>
    public const string Pipeline = "pipeline";

    /// <summary>A memory.</summary>
    public const string Memory = "memory";

    /// <summary>A search app.</summary>
    public const string SearchApp = "search_app";

    /// <summary>Every kind that takes grants.</summary>
    public static IReadOnlyList<string> All { get; } = [Dataset, Agent, Pipeline, Memory, SearchApp];

    /// <summary>Whether a kind takes grants.</summary>
    public static bool Takes(string kind) => All.Contains(kind, StringComparer.Ordinal);
}

/// <summary>The wire names of the principals a grant names.</summary>
public static class GrantPrincipalKinds
{
    /// <summary>A user, a member of the resource's workspace.</summary>
    public const string User = "user";

    /// <summary>A group of the platform (FR-ID-007), whose members who belong to the workspace hold the grant.</summary>
    public const string Group = "group";
}

/// <summary>A grant of a role on a resource, as the API shows it.</summary>
/// <param name="Id">The grant's id.</param>
/// <param name="ResourceKind">The kind of resource.</param>
/// <param name="ResourceId">The resource's id.</param>
/// <param name="PrincipalKind"><c>user</c> or <c>group</c>.</param>
/// <param name="PrincipalId">The user's or the group's id.</param>
/// <param name="PrincipalName">The user's display name and address, or the group's name.</param>
/// <param name="Role"><c>viewer</c>, <c>editor</c> or <c>admin</c>.</param>
/// <param name="CreatedAt">When it was granted.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantDto(Guid Id, string ResourceKind, string ResourceId, string PrincipalKind, string PrincipalId, string PrincipalName, string Role, DateTimeOffset CreatedAt);

/// <summary>A grant to make, or to change when the principal holds one on the resource already.</summary>
/// <param name="PrincipalKind"><c>user</c> or <c>group</c>.</param>
/// <param name="PrincipalId">The user's or the group's id.</param>
/// <param name="Role"><c>viewer</c>, <c>editor</c> or <c>admin</c>.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ResourceGrantRequest(string PrincipalKind, string PrincipalId, string Role);

/// <summary>A group a grant can name, for the picker.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="DisplayName">Its name.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GrantableGroupDto(Guid Id, string DisplayName);

/// <summary>The stable codes of the grants' errors.</summary>
public static class GrantErrorCodes
{
    /// <summary>The user is not a member of the resource's workspace.</summary>
    public const string NotAMember = "grant.not_a_member";

    /// <summary>No group has that id.</summary>
    public const string UnknownGroup = "grant.unknown_group";

    /// <summary>The grant does not exist.</summary>
    public const string NotFound = "grant.not_found";
}

/// <summary>
/// Who the caller is for document-level access (FR-CON-011; design document 07, section 3.3): their principals, the user
/// and the groups they belong to, and their role in the workspace. A caller who is no user, such as a public embed's
/// visitor, has no principal and no role.
/// </summary>
/// <param name="User">The user who acts, if one does.</param>
/// <param name="Role">Their role in the current workspace.</param>
/// <param name="Principals">Their principals, as the index writes them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CallerAccess(UserId? User, WorkspaceRole? Role, IReadOnlyList<string> Principals)
{
    /// <summary>No one: no principal, no role.</summary>
    public static CallerAccess Nobody { get; } = new(null, null, []);

    /// <summary>The workspace's owners and admins see every document of the datasets they may read.</summary>
    public bool SeesEveryDocument => Role is { } role && role.IsAtLeast(WorkspaceRole.Admin);
}

/// <summary>
/// The caller's principals for document-level access: their user, and the platform groups they belong to (WP-10.1's
/// group memberships). The Identity module implements it.
/// </summary>
public interface IAccessPrincipals
{
    /// <summary>The caller's access in the current workspace.</summary>
    Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken);
}

/// <summary>The users and groups that source principals name, as far as the platform knows them.</summary>
/// <param name="Users">The active users, by lower-case address.</param>
/// <param name="Groups">The groups, by the name or provider id asked for.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DirectoryMatches(IReadOnlyDictionary<string, UserId> Users, IReadOnlyDictionary<string, Guid> Groups)
{
    /// <summary>Nothing found.</summary>
    public static DirectoryMatches None { get; } = new(new Dictionary<string, UserId>(), new Dictionary<string, Guid>());
}

/// <summary>Finds the platform's users and groups that a source's principals name. The Identity module implements it.</summary>
public interface IPrincipalDirectory
{
    /// <summary>
    /// The active users with the addresses given, ignoring case, and the groups whose identity provider's id or name is one
    /// of those given, ignoring case.
    /// </summary>
    Task<DirectoryMatches> FindAsync(IReadOnlyCollection<string> emails, IReadOnlyCollection<string> groups, CancellationToken cancellationToken);
}
