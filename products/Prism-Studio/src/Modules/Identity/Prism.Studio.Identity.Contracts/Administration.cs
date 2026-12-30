namespace Prism.Studio.Identity.Contracts;

/// <summary>The role a directory group holds in a workspace, as the operator's list of groups shows it.</summary>
/// <param name="Workspace">The workspace's identifier: its slug.</param>
/// <param name="Name">The workspace's name.</param>
/// <param name="Role">The role the group's members hold there: <c>viewer</c>, <c>builder</c> or <c>admin</c>.</param>
public sealed record GroupWorkspaceRole(string Workspace, string Name, string Role);

/// <summary>What the operator's administration of accounts and directory groups asks about workspaces, which the Workspaces module answers
/// (L08, section 2): the workspaces of several people at once, the workspaces a person alone owns, and the roles groups hold. Each answer reads
/// across workspaces, in a system scope that is recorded. Until the Workspaces module is registered nobody belongs to a workspace.</summary>
public interface IAccountWorkspaces
{
    /// <summary>The workspaces of each person given, with their strongest role in each, directly or through a directory group. A person who
    /// belongs to none has no entry.</summary>
    ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<UserWorkspace>>> OfAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken);

    /// <summary>The names of the workspaces, not being deleted, of which the person is the only owner: deleting their account would leave each
    /// without one.</summary>
    ValueTask<IReadOnlyList<string>> OwnedAloneAsync(Guid user, CancellationToken cancellationToken);

    /// <summary>The roles each group given holds, by workspace. A group that holds none has no entry.</summary>
    ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>> RolesOfGroupsAsync(IReadOnlyCollection<Guid> groups, CancellationToken cancellationToken);
}
