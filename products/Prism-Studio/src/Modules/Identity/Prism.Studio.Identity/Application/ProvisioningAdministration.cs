using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>A provisioning token as administrators see it: never its secret.</summary>
/// <param name="Id">The token's id.</param>
/// <param name="Name">Its name, such as the identity provider's.</param>
/// <param name="Prefix">The prefix that tells tokens apart.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">When it stops working, if it does.</param>
/// <param name="LastUsedAt">When it was last used, to the minute.</param>
/// <param name="RevokedAt">When it was revoked.</param>
internal sealed record ScimTokenResponse(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>A provisioning token just made, with its secret, which is shown this once.</summary>
/// <param name="Token">The token.</param>
/// <param name="Secret">The whole token, for the identity provider's SCIM settings.</param>
/// <param name="ScimBaseUrl">The address of the SCIM endpoints, for the identity provider's settings.</param>
internal sealed record CreatedScimTokenResponse(ScimTokenResponse Token, string Secret, string ScimBaseUrl);

/// <summary>A request to make a provisioning token.</summary>
/// <param name="Name">A name, such as the identity provider's.</param>
/// <param name="ExpiresAt">When it stops working; it never does without one.</param>
internal sealed record CreateScimTokenRequest(string Name, DateTimeOffset? ExpiresAt = null);

/// <summary>A role a group grants in a workspace.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="Role"><c>admin</c>, <c>editor</c> or <c>viewer</c>.</param>
/// <param name="WorkspaceName">The workspace's name, in answers.</param>
internal sealed record GroupRoleResponse(WorkspaceId WorkspaceId, string Role, string? WorkspaceName = null);

/// <summary>A group an identity provider provisioned, with the roles it grants.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="ExternalId">The identity provider's id for it.</param>
/// <param name="MemberCount">How many members it has.</param>
/// <param name="Roles">The roles its members hold in workspaces.</param>
internal sealed record GroupResponse(Guid Id, string DisplayName, string? ExternalId, int MemberCount, IReadOnlyList<GroupRoleResponse> Roles);

/// <summary>The roles a group grants, replacing those it granted before.</summary>
/// <param name="Roles">One role in each workspace; an empty list grants nothing.</param>
internal sealed record SetGroupRolesRequest(IReadOnlyList<GroupRoleRequest> Roles);

/// <summary>A role a group grants in a workspace.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="Role"><c>admin</c>, <c>editor</c> or <c>viewer</c>.</param>
internal sealed record GroupRoleRequest(WorkspaceId WorkspaceId, string Role);

internal sealed record ListScimTokensQuery : IQuery<IReadOnlyList<ScimTokenResponse>>;

internal sealed record CreateScimTokenCommand(UserId Administrator, string Name, DateTimeOffset? ExpiresAt) : ICommand<CreatedScimTokenResponse>;

internal sealed record RevokeScimTokenCommand(Guid Token) : ICommand<bool>;

internal sealed record ListGroupsQuery : IQuery<IReadOnlyList<GroupResponse>>;

internal sealed record SetGroupRolesCommand(Guid Group, IReadOnlyList<GroupRoleRequest> Roles) : ICommand<GroupResponse>;

internal sealed record ResetUserMfaCommand(UserId User) : ICommand<bool>;

/// <summary>The provisioning tokens, newest first.</summary>
internal sealed class ListScimTokensHandler(IdentityDbContext context) : IQueryHandler<ListScimTokensQuery, IReadOnlyList<ScimTokenResponse>>
{
    public async Task<Result<IReadOnlyList<ScimTokenResponse>>> HandleAsync(ListScimTokensQuery query, CancellationToken cancellationToken) =>
        (await context.ScimTokens.AsNoTracking().OrderByDescending(token => token.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(ProvisioningAdministration.Response).ToList();
}

/// <summary>Makes a provisioning token (FR-ID-007); its secret is returned this once and only its hash is kept.</summary>
internal sealed class CreateScimTokenHandler(IdentityDbContext context, IdentityModuleOptions options, TimeProvider timeProvider) : ICommandHandler<CreateScimTokenCommand, CreatedScimTokenResponse>
{
    public Task<Result<CreatedScimTokenResponse>> HandleAsync(CreateScimTokenCommand command, CancellationToken cancellationToken)
    {
        var name = command.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ScimToken.MaximumNameLength)
        {
            return Task.FromResult<Result<CreatedScimTokenResponse>>(new ValidationError("name", $"Enter a name of 1 to {ScimToken.MaximumNameLength} characters."));
        }

        var now = timeProvider.GetUtcNow();
        if (command.ExpiresAt is { } expires && expires <= now)
        {
            return Task.FromResult<Result<CreatedScimTokenResponse>>(new ValidationError("expiresAt", "Choose a time in the future."));
        }

        var secret = ScimTokenSecret.New();
        var token = new ScimToken(new IdFactory(timeProvider).NewGuid(), name, secret, command.Administrator, command.ExpiresAt, now);
        context.ScimTokens.Add(token);
        var baseUrl = $"{(options.PublicBaseUrl ?? string.Empty).TrimEnd('/')}{ScimSchemas.BasePath}";
        return Task.FromResult<Result<CreatedScimTokenResponse>>(new CreatedScimTokenResponse(ProvisioningAdministration.Response(token), secret.Value, baseUrl));
    }
}

/// <summary>Revokes a provisioning token: the identity provider's next call with it is refused.</summary>
internal sealed class RevokeScimTokenHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RevokeScimTokenCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeScimTokenCommand command, CancellationToken cancellationToken)
    {
        var token = await context.ScimTokens.SingleOrDefaultAsync(candidate => candidate.Id == command.Token, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return Error.NotFound(IdentityErrorCodes.ScimTokenNotFound, "There is no provisioning token with this id.");
        }

        token.Revoke(timeProvider.GetUtcNow());
        return true;
    }
}

/// <summary>The groups the identity providers provisioned, by name, with the roles each grants.</summary>
internal sealed class ListGroupsHandler(IdentityDbContext context) : IQueryHandler<ListGroupsQuery, IReadOnlyList<GroupResponse>>
{
    public async Task<Result<IReadOnlyList<GroupResponse>>> HandleAsync(ListGroupsQuery query, CancellationToken cancellationToken)
    {
        var groups = await context.Groups.AsNoTracking().Include(group => group.Members).Include(group => group.Roles).AsSplitQuery()
            .OrderBy(group => group.DisplayName).ThenBy(group => group.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var names = await ProvisioningAdministration.WorkspaceNamesAsync(context, groups.SelectMany(group => group.Roles).Select(role => role.WorkspaceId), cancellationToken).ConfigureAwait(false);
        return groups.Select(group => ProvisioningAdministration.Response(group, names)).ToList();
    }
}

/// <summary>
/// Maps a group to roles in workspaces (FR-ID-007), replacing the mapping before; its members' memberships follow at
/// once. A workspace must exist and not be personal: a personal workspace has one member, its owner.
/// </summary>
internal sealed class SetGroupRolesHandler(IdentityDbContext context, GroupRoleReconciler reconciler, TimeProvider timeProvider) : ICommandHandler<SetGroupRolesCommand, GroupResponse>
{
    public async Task<Result<GroupResponse>> HandleAsync(SetGroupRolesCommand command, CancellationToken cancellationToken)
    {
        var group = await context.Groups.Include(candidate => candidate.Members).Include(candidate => candidate.Roles).AsSplitQuery()
            .SingleOrDefaultAsync(candidate => candidate.Id == command.Group, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return Error.NotFound(IdentityErrorCodes.GroupNotFound, "There is no group with this id.");
        }

        var roles = new List<(WorkspaceId Workspace, WorkspaceRole Role)>();
        foreach (var requested in command.Roles ?? [])
        {
            if (!WorkspaceRoles.TryParse(requested.Role, out var role) || role == WorkspaceRole.Owner)
            {
                return new ValidationError("roles", "A group grants admin, editor or viewer.");
            }

            roles.Add((requested.WorkspaceId, role));
        }

        var wanted = roles.Select(role => role.Workspace).ToList();
        var shared = await context.Workspaces.Where(workspace => wanted.Contains(workspace.Id) && workspace.DeletedAt == null && !workspace.IsPersonal).Select(workspace => workspace.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (wanted.Except(shared).FirstOrDefault() is { IsEmpty: false } missing)
        {
            return new ValidationError("roles", $"The workspace {missing} does not exist or is personal.");
        }

        var mapped = group.MapRoles(roles, timeProvider.GetUtcNow());
        if (mapped.IsFailure)
        {
            return mapped.Error;
        }

        await reconciler.ReconcileAsync([.. group.Members.Select(member => member.UserId)], mapped.Value, [group], cancellationToken).ConfigureAwait(false);
        var names = await ProvisioningAdministration.WorkspaceNamesAsync(context, group.Roles.Select(role => role.WorkspaceId), cancellationToken).ConfigureAwait(false);
        return ProvisioningAdministration.Response(group, names);
    }
}

/// <summary>Removes every second factor of a user who lost them (FR-ID-005, FR-ADM-001); the user's sessions end.</summary>
internal sealed class ResetUserMfaHandler(MfaService mfa) : ICommandHandler<ResetUserMfaCommand, bool>
{
    public Task<Result<bool>> HandleAsync(ResetUserMfaCommand command, CancellationToken cancellationToken) => mfa.ResetAsync(command.User, cancellationToken);
}

internal static class ProvisioningAdministration
{
    public static ScimTokenResponse Response(ScimToken token) =>
        new(token.Id, token.Name, token.Prefix, token.CreatedAt, token.ExpiresAt, token.LastUsedAt, token.RevokedAt);

    public static GroupResponse Response(Group group, IReadOnlyDictionary<WorkspaceId, string> names) =>
        new(group.Id, group.DisplayName, group.ExternalId, group.Members.Count, [.. group.Roles.Select(role => new GroupRoleResponse(role.WorkspaceId, role.Role.ToWireName(), names.GetValueOrDefault(role.WorkspaceId)))]);

    public static async Task<IReadOnlyDictionary<WorkspaceId, string>> WorkspaceNamesAsync(IdentityDbContext context, IEnumerable<WorkspaceId> workspaces, CancellationToken cancellationToken)
    {
        var ids = workspaces.Distinct().ToList();
        return await context.Workspaces.AsNoTracking().Where(workspace => ids.Contains(workspace.Id)).ToDictionaryAsync(workspace => workspace.Id, workspace => workspace.Name, cancellationToken).ConfigureAwait(false);
    }
}
