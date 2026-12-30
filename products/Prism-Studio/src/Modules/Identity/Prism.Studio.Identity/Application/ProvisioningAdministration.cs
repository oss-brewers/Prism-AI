using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;
using ValidationError = Prism.Studio.Kernel.ValidationError;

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

/// <summary>A group an identity provider provisioned.</summary>
/// <param name="Id">The group's id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="ExternalId">The identity provider's id for it.</param>
/// <param name="MemberCount">How many members it has.</param>
internal sealed record GroupResponse(Guid Id, string DisplayName, string? ExternalId, int MemberCount)
{
    /// <summary>The workspaces in which the group holds a role, and the role its members hold there; empty when it holds none. Added after
    /// 1.0.0, so a property the description does not require.</summary>
    public IReadOnlyList<GroupWorkspaceRole>? Roles { get; init; }
}

/// <summary>What an identity provider's SCIM settings need besides a token, which is shown once when it is made.</summary>
/// <param name="ScimBaseUrl">The address of the SCIM endpoints.</param>
internal sealed record ScimSettingsResponse(string ScimBaseUrl);

internal sealed record ListScimTokensQuery : IQuery<IReadOnlyList<ScimTokenResponse>>;

internal sealed record CreateScimTokenCommand(UserId Administrator, string Name, DateTimeOffset? ExpiresAt) : ICommand<CreatedScimTokenResponse>;

internal sealed record RevokeScimTokenCommand(Guid Token) : ICommand<bool>;

internal sealed record ListGroupsQuery : IQuery<IReadOnlyList<GroupResponse>>;

internal sealed record ResetUserMfaCommand(UserId User) : ICommand<bool>;

/// <summary>The provisioning tokens, newest first.</summary>
internal sealed class ListScimTokensHandler(IdentityDbContext context) : IQueryHandler<ListScimTokensQuery, IReadOnlyList<ScimTokenResponse>>
{
    public async Task<Kernel.Result<IReadOnlyList<ScimTokenResponse>>> HandleAsync(ListScimTokensQuery query, CancellationToken cancellationToken) =>
        (await context.ScimTokens.AsNoTracking().OrderByDescending(token => token.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(ProvisioningAdministration.Response).ToList();
}

/// <summary>Makes a provisioning token (FR-ID-007); its secret is returned this once and only its hash is kept.</summary>
internal sealed class CreateScimTokenHandler(IdentityDbContext context, IdentityModuleOptions options, TimeProvider timeProvider) : ICommandHandler<CreateScimTokenCommand, CreatedScimTokenResponse>
{
    public Task<Kernel.Result<CreatedScimTokenResponse>> HandleAsync(CreateScimTokenCommand command, CancellationToken cancellationToken)
    {
        var name = command.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ScimToken.MaximumNameLength)
        {
            return Task.FromResult<Kernel.Result<CreatedScimTokenResponse>>(new ValidationError("name", $"Enter a name of 1 to {ScimToken.MaximumNameLength} characters."));
        }

        var now = timeProvider.GetUtcNow();
        if (command.ExpiresAt is { } expires && expires <= now)
        {
            return Task.FromResult<Kernel.Result<CreatedScimTokenResponse>>(new ValidationError("expiresAt", "Choose a time in the future."));
        }

        var secret = ScimTokenSecret.New();
        var token = new ScimToken(new IdFactory(timeProvider).NewGuid(), name, secret, command.Administrator, command.ExpiresAt, now);
        context.ScimTokens.Add(token);
        var baseUrl = $"{(options.PublicBaseUrl ?? string.Empty).TrimEnd('/')}{ScimSchemas.BasePath}";
        return Task.FromResult<Kernel.Result<CreatedScimTokenResponse>>(new CreatedScimTokenResponse(ProvisioningAdministration.Response(token), secret.Value, baseUrl));
    }
}

/// <summary>Revokes a provisioning token: the identity provider's next call with it is refused.</summary>
internal sealed class RevokeScimTokenHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RevokeScimTokenCommand, bool>
{
    public async Task<Kernel.Result<bool>> HandleAsync(RevokeScimTokenCommand command, CancellationToken cancellationToken)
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

/// <summary>The groups the identity providers provisioned, by name, each with the roles it holds in workspaces, which the Workspaces module
/// keeps.</summary>
internal sealed class ListGroupsHandler(IdentityDbContext context, IAccountWorkspaces workspaces) : IQueryHandler<ListGroupsQuery, IReadOnlyList<GroupResponse>>
{
    public async Task<Kernel.Result<IReadOnlyList<GroupResponse>>> HandleAsync(ListGroupsQuery query, CancellationToken cancellationToken)
    {
        var groups = await context.Groups.AsNoTracking().Include(group => group.Members)
            .OrderBy(group => group.DisplayName).ThenBy(group => group.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var roles = await workspaces.RolesOfGroupsAsync([.. groups.Select(group => group.Id)], cancellationToken).ConfigureAwait(false);
        return groups.Select(group => ProvisioningAdministration.Response(group) with { Roles = roles.TryGetValue(group.Id, out var held) ? held : [] }).ToList();
    }
}

/// <summary>Removes every second factor of a user who lost them (FR-ID-005, FR-ADM-001); the user's sessions end.</summary>
internal sealed class ResetUserMfaHandler(MfaService mfa) : ICommandHandler<ResetUserMfaCommand, bool>
{
    public Task<Kernel.Result<bool>> HandleAsync(ResetUserMfaCommand command, CancellationToken cancellationToken) => mfa.ResetAsync(command.User, cancellationToken);
}

internal static class ProvisioningAdministration
{
    public static ScimTokenResponse Response(ScimToken token) =>
        new(token.Id, token.Name, token.Prefix, token.CreatedAt, token.ExpiresAt, token.LastUsedAt, token.RevokedAt);

    public static GroupResponse Response(Group group) => new(group.Id, group.DisplayName, group.ExternalId, group.Members.Count);
}
