using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>A user as the administration console lists them (FR-ADM-001).</summary>
/// <param name="Id">The user's id.</param>
/// <param name="Email">The email address.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="Status"><c>active</c>, <c>deactivated</c> or <c>deleted</c> (while the deletion job runs).</param>
/// <param name="IsPlatformAdmin">Whether the user administers the platform.</param>
/// <param name="EmailConfirmed">Whether the address is confirmed.</param>
/// <param name="SignsInWithPassword">Whether the account has a password, rather than signing in through a provider only.</param>
/// <param name="CreatedAt">When the account was made.</param>
/// <param name="LastSignInAt">When the user last signed in.</param>
internal sealed record AdminUserResponse(UserId Id, string Email, string DisplayName, string Status, bool IsPlatformAdmin, bool EmailConfirmed, bool SignsInWithPassword, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt);

/// <summary>A page of users.</summary>
/// <param name="Items">The users, oldest first.</param>
/// <param name="NextCursor">What to pass as <c>cursor</c> for the next page; null on the last.</param>
internal sealed record AdminUserPage(IReadOnlyList<AdminUserResponse> Items, string? NextCursor);

/// <summary>A workspace as the administration console lists them (FR-ADM-001).</summary>
/// <param name="Id">The workspace's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsPersonal">Whether it is its owner's personal workspace.</param>
/// <param name="OwnerId">The owner.</param>
/// <param name="OwnerEmail">The owner's address.</param>
/// <param name="MemberCount">How many members it has.</param>
/// <param name="CreatedAt">When it was made.</param>
internal sealed record AdminWorkspaceResponse(WorkspaceId Id, string Name, bool IsPersonal, UserId OwnerId, string OwnerEmail, int MemberCount, DateTimeOffset CreatedAt);

/// <summary>A page of workspaces.</summary>
/// <param name="Items">The workspaces, oldest first.</param>
/// <param name="NextCursor">What to pass as <c>cursor</c> for the next page; null on the last.</param>
internal sealed record AdminWorkspacePage(IReadOnlyList<AdminWorkspaceResponse> Items, string? NextCursor);

/// <summary>An account an administrator creates.</summary>
/// <param name="Email">The address, which counts as confirmed.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="Password">The first password, which the administrator hands to the user.</param>
/// <param name="IsPlatformAdmin">Whether the user administers the platform.</param>
internal sealed record CreateUserRequest(string Email, string DisplayName, string Password, bool IsPlatformAdmin = false);

/// <summary>A new password an administrator sets.</summary>
/// <param name="NewPassword">The password.</param>
internal sealed record AdminResetPasswordRequest(string NewPassword);

internal sealed record ListUsersQuery(string? Search, string? Status, string? Cursor, int Limit) : IQuery<AdminUserPage>;

internal sealed record ListAllWorkspacesQuery(string? Search, string? Cursor, int Limit) : IQuery<AdminWorkspacePage>;

internal sealed record AdminCreateUserCommand(string Email, string DisplayName, string Password, bool IsPlatformAdmin) : ICommand<AdminUserResponse>;

internal sealed record SetUserActiveCommand(UserId User, bool Active) : ICommand<AdminUserResponse>;

internal sealed record AdminResetPasswordCommand(UserId User, string NewPassword) : ICommand<bool>;

internal sealed record SetPlatformAdminCommand(UserId User, bool IsPlatformAdmin) : ICommand<AdminUserResponse>;

internal sealed record AdminDeleteUserCommand(UserId User) : ICommand<bool>;

internal sealed record AdminDeleteWorkspaceCommand(WorkspaceId Workspace, UserId Administrator) : ICommand<bool>;

/// <summary>What the administration of users shares: the answers, the last-administrator rule and ending sessions.</summary>
internal static class UserAdministration
{
    public const int MaximumPage = 200;

    public static Error LastPlatformAdmin { get; } = Error.Conflict(IdentityErrorCodes.LastPlatformAdmin, "The platform must keep an active platform administrator: make another user one first.");

    public static AdminUserResponse Response(User user) => new(
        user.Id,
        user.Email,
        user.DisplayName,
        user.Status switch
        {
            UserStatus.Active => "active",
            UserStatus.Disabled => "deactivated",
            _ => "deleted",
        },
        user.IsPlatformAdmin,
        user.EmailConfirmed,
        user.PasswordHash is not null,
        user.CreatedAt,
        user.LastSignInAt);

    /// <summary>A user who is not deleted, or the error.</summary>
    public static async Task<Result<User>> LoadAsync(IdentityDbContext context, UserId id, CancellationToken cancellationToken) =>
        await context.Users.SingleOrDefaultAsync(user => user.Id == id && user.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false) is { } user
            ? user
            : IdentityErrors.UserNotFound;

    /// <summary>Whether an active platform administrator other than the user would remain.</summary>
    public static Task<bool> AnotherAdministratorAsync(IdentityDbContext context, UserId user, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(candidate => candidate.Id != user && candidate.IsPlatformAdmin && candidate.Status == UserStatus.Active, cancellationToken);

    /// <summary>Ends every session of the user, on every host: the next request of each is refused.</summary>
    public static async Task EndSessionsAsync(IdentityDbContext context, UserId user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await foreach (var session in context.Sessions.Where(session => session.UserId == user && session.RevokedAt == null).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            session.Revoke(now);
        }
    }

    public static int PageSize(int limit) => Math.Clamp(limit, 1, MaximumPage);

    /// <summary>The offset a cursor of these lists holds; the first page for none or one that is not theirs.</summary>
    public static int OffsetOf(string? cursor) =>
        Cursors.Decode(cursor ?? string.Empty) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal)
        && int.TryParse(decoded.AsSpan(3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at)
            ? at
            : 0;

    /// <summary>The cursor of the page after the one at the offset, when there is one.</summary>
    public static string? NextCursor(int offset, int size, bool more) =>
        more ? Cursors.Encode("at:" + (offset + size).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;

    /// <summary>A pattern of <c>ILIKE</c> that finds the text anywhere, its wildcards taken literally.</summary>
    public static string Contains(string text) =>
        $"%{text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
}

/// <summary>Lists the users, oldest first, by address or name and by status.</summary>
internal sealed class ListUsersHandler(IdentityDbContext context) : IQueryHandler<ListUsersQuery, AdminUserPage>
{
    public async Task<Result<AdminUserPage>> HandleAsync(ListUsersQuery query, CancellationToken cancellationToken)
    {
        var users = context.Users.AsNoTracking();
        users = query.Status switch
        {
            "active" => users.Where(user => user.Status == UserStatus.Active),
            "deactivated" => users.Where(user => user.Status == UserStatus.Disabled),
            "deleted" => users.Where(user => user.Status == UserStatus.Deleted),
            null or "" => users.Where(user => user.Status != UserStatus.Deleted),
            _ => users.Where(user => false),
        };
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = UserAdministration.Contains(query.Search);
            users = users.Where(user => EF.Functions.ILike(user.Email, pattern) || EF.Functions.ILike(user.DisplayName, pattern));
        }

        var size = UserAdministration.PageSize(query.Limit);
        var offset = UserAdministration.OffsetOf(query.Cursor);
        var page = await users.OrderBy(user => user.CreatedAt).ThenBy(user => user.Id).Skip(offset).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminUserPage([.. page.Take(size).Select(UserAdministration.Response)], UserAdministration.NextCursor(offset, size, page.Count > size));
    }
}

/// <summary>Lists every workspace that is not deleted, oldest first, by name or owner's address.</summary>
internal sealed class ListAllWorkspacesHandler(IdentityDbContext context) : IQueryHandler<ListAllWorkspacesQuery, AdminWorkspacePage>
{
    public async Task<Result<AdminWorkspacePage>> HandleAsync(ListAllWorkspacesQuery query, CancellationToken cancellationToken)
    {
        var rows = from workspace in context.Workspaces.AsNoTracking()
                   join owner in context.Users.AsNoTracking() on workspace.OwnerUserId equals owner.Id
                   where workspace.DeletedAt == null
                   select new { Workspace = workspace, OwnerEmail = owner.Email };
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = UserAdministration.Contains(query.Search);
            rows = rows.Where(row => EF.Functions.ILike(row.Workspace.Name, pattern) || EF.Functions.ILike(row.OwnerEmail, pattern));
        }

        var size = UserAdministration.PageSize(query.Limit);
        var offset = UserAdministration.OffsetOf(query.Cursor);
        var page = await rows.OrderBy(row => row.Workspace.CreatedAt).ThenBy(row => row.Workspace.Id).Skip(offset).Take(size + 1)
            .Select(row => new
            {
                row.Workspace.Id,
                row.Workspace.Name,
                row.Workspace.IsPersonal,
                row.Workspace.OwnerUserId,
                row.OwnerEmail,
                Members = context.Memberships.Count(member => member.WorkspaceId == row.Workspace.Id),
                row.Workspace.CreatedAt,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminWorkspacePage(
            [.. page.Take(size).Select(row => new AdminWorkspaceResponse(row.Id, row.Name, row.IsPersonal, row.OwnerUserId, row.OwnerEmail, row.Members, row.CreatedAt))],
            UserAdministration.NextCursor(offset, size, page.Count > size));
    }
}

/// <summary>
/// Creates an account for someone (FR-ADM-001): the address counts as confirmed, as an administrator vouches for it,
/// and the user gets a personal workspace as a registered user does. A taken address is refused.
/// </summary>
internal sealed class AdminCreateUserHandler(IdentityDbContext context, IPasswordHasher hasher, TimeProvider timeProvider) : ICommandHandler<AdminCreateUserCommand, AdminUserResponse>
{
    public async Task<Result<AdminUserResponse>> HandleAsync(AdminCreateUserCommand command, CancellationToken cancellationToken)
    {
        var normalised = EmailAddress.Normalise(command.Email);
        if (normalised.IsFailure)
        {
            return normalised.Error;
        }

        if (await context.Users.AnyAsync(user => user.Email == normalised.Value, cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict(IdentityErrorCodes.EmailTaken, "Another account has this email address.");
        }

        var user = User.Create(UserId.New(new IdFactory(timeProvider)), normalised.Value, command.DisplayName, hasher.Hash(command.Password), command.IsPlatformAdmin, timeProvider.GetUtcNow());
        if (user.IsFailure)
        {
            return user.Error;
        }

        user.Value.ConfirmByAdministrator();
        context.Users.Add(user.Value);
        return UserAdministration.Response(user.Value);
    }
}

/// <summary>
/// Activates or deactivates a user (FR-ADM-001). A deactivated user cannot sign in, and their sessions end at once; the
/// last active platform administrator cannot be deactivated.
/// </summary>
internal sealed class SetUserActiveHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<SetUserActiveCommand, AdminUserResponse>
{
    public async Task<Result<AdminUserResponse>> HandleAsync(SetUserActiveCommand command, CancellationToken cancellationToken)
    {
        var user = await UserAdministration.LoadAsync(context, command.User, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (command.Active)
        {
            user.Value.Enable();
            return UserAdministration.Response(user.Value);
        }

        if (user.Value.IsPlatformAdmin && !await UserAdministration.AnotherAdministratorAsync(context, user.Value.Id, cancellationToken).ConfigureAwait(false))
        {
            return UserAdministration.LastPlatformAdmin;
        }

        user.Value.Disable();
        await UserAdministration.EndSessionsAsync(context, user.Value.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return UserAdministration.Response(user.Value);
    }
}

/// <summary>Sets a user's password (FR-ADM-001); every session of the user ends.</summary>
internal sealed class AdminResetPasswordHandler(IdentityDbContext context, IPasswordHasher hasher, TimeProvider timeProvider) : ICommandHandler<AdminResetPasswordCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(AdminResetPasswordCommand command, CancellationToken cancellationToken)
    {
        var user = await UserAdministration.LoadAsync(context, command.User, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return user.Error;
        }

        user.Value.SetPasswordHash(hasher.Hash(command.NewPassword));
        await UserAdministration.EndSessionsAsync(context, user.Value.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>
/// Grants or revokes platform administration (FR-ADM-001). A grant applies from the user's next sign-in; a revocation
/// ends their sessions at once. The last active platform administrator keeps it.
/// </summary>
internal sealed class SetPlatformAdminHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<SetPlatformAdminCommand, AdminUserResponse>
{
    public async Task<Result<AdminUserResponse>> HandleAsync(SetPlatformAdminCommand command, CancellationToken cancellationToken)
    {
        var user = await UserAdministration.LoadAsync(context, command.User, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (user.Value.IsPlatformAdmin == command.IsPlatformAdmin)
        {
            return UserAdministration.Response(user.Value);
        }

        if (!command.IsPlatformAdmin)
        {
            if (!await UserAdministration.AnotherAdministratorAsync(context, user.Value.Id, cancellationToken).ConfigureAwait(false))
            {
                return UserAdministration.LastPlatformAdmin;
            }

            await UserAdministration.EndSessionsAsync(context, user.Value.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }

        user.Value.SetPlatformAdmin(command.IsPlatformAdmin);
        return UserAdministration.Response(user.Value);
    }
}

/// <summary>
/// Deletes a user's account (FR-ADM-001), as the user can (FR-ID-042): workspaces they own besides their personal one
/// must be transferred or deleted first, the account stops at once, and the deletion job removes its personal data. The
/// last active platform administrator cannot be deleted.
/// </summary>
internal sealed class AdminDeleteUserHandler(IdentityDbContext context, IJobScheduler jobs, TimeProvider timeProvider) : ICommandHandler<AdminDeleteUserCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(AdminDeleteUserCommand command, CancellationToken cancellationToken)
    {
        var user = await UserAdministration.LoadAsync(context, command.User, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (user.Value.IsPlatformAdmin && !await UserAdministration.AnotherAdministratorAsync(context, user.Value.Id, cancellationToken).ConfigureAwait(false))
        {
            return UserAdministration.LastPlatformAdmin;
        }

        var owned = await AccountDeletion.OwnedWorkspacesAsync(context, user.Value.Id, cancellationToken).ConfigureAwait(false);
        if (owned.Count > 0)
        {
            return Error.Conflict(IdentityErrorCodes.OwnsWorkspaces, $"The user owns {string.Join(", ", owned.Select(name => $"\"{name}\""))}. Transfer or delete them first.");
        }

        user.Value.MarkDeleted();
        await UserAdministration.EndSessionsAsync(context, user.Value.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        jobs.Schedule(context, AccountDeletionJob.Envelope(user.Value.Id, new IdFactory(timeProvider)));
        return true;
    }
}

/// <summary>
/// Deletes any workspace but a personal one (FR-ADM-001), as its owner can: nobody enters it from then on, and the
/// deletion job removes its data. A personal workspace goes with its account.
/// </summary>
internal sealed class AdminDeleteWorkspaceHandler(IdentityDbContext context, IJobScheduler jobs, TimeProvider timeProvider) : ICommandHandler<AdminDeleteWorkspaceCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(AdminDeleteWorkspaceCommand command, CancellationToken cancellationToken)
    {
        var workspace = await context.Workspaces
            .Include(candidate => candidate.Members)
            .Include(candidate => candidate.Invitations)
            .AsSplitQuery()
            .SingleOrDefaultAsync(candidate => candidate.Id == command.Workspace && candidate.DeletedAt == null, cancellationToken).ConfigureAwait(false);
        if (workspace is null)
        {
            return WorkspaceErrors.NotFound;
        }

        if (workspace.IsPersonal)
        {
            return Error.Conflict(WorkspaceErrorCodes.PersonalFixed, "A personal workspace goes with its account: delete the user instead.");
        }

        var deleted = workspace.Delete(ownerHasAnotherWorkspace: true, timeProvider.GetUtcNow());
        if (deleted.IsFailure)
        {
            return deleted.Error;
        }

        jobs.Schedule(context, WorkspaceDeletionJob.Envelope(command.Workspace, command.Administrator, new IdFactory(timeProvider)));
        return true;
    }
}

/// <summary>Checks the passwords an administrator sets.</summary>
internal sealed class AdminPasswordValidators(IdentityModuleOptions options) :
    IRequestValidator<AdminCreateUserCommand>,
    IRequestValidator<AdminResetPasswordCommand>
{
    public IEnumerable<KeyValuePair<string, string>> Validate(AdminCreateUserCommand request) =>
        PasswordPolicy.Check(request.Password, options.MinimumPasswordLength, "password", request.Email);

    public IEnumerable<KeyValuePair<string, string>> Validate(AdminResetPasswordCommand request) =>
        PasswordPolicy.Check(request.NewPassword, options.MinimumPasswordLength, "newPassword");
}
