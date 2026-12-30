using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Endpoints;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Persistence;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;
using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>An account as the deployment's operator reads it (design 12, section 6.13; L08, section 2).</summary>
/// <param name="Id">The account's id, as <c>GET /me</c> gives it.</param>
/// <param name="Name">The person's name.</param>
/// <param name="Email">Their address.</param>
/// <param name="State"><c>active</c>, <c>disabled</c> (an operator or the identity provider stopped it signing in) or <c>deleted</c>.</param>
/// <param name="IsOperator">Whether the account is an operator of the deployment.</param>
/// <param name="Mfa">Whether the account has a second factor, and which.</param>
/// <param name="CreatedAt">When the account was made.</param>
/// <param name="Workspaces">The workspaces the person belongs to, with their strongest role in each, directly or through a directory group.</param>
internal sealed record AdminUserView(Guid Id, string Name, string Email, string State, bool IsOperator, MfaSummary Mfa, DateTimeOffset CreatedAt, IReadOnlyList<UserWorkspace> Workspaces)
{
    /// <summary>When the person last signed in; null when they never did.</summary>
    public DateTimeOffset? LastSignInAt { get; init; }

    /// <summary>Whether the address is confirmed.</summary>
    public bool EmailConfirmed { get; init; }

    /// <summary>Whether an identity provider provisions the account over SCIM, and so changes it again at its next synchronisation.</summary>
    public bool Provisioned { get; init; }

    /// <summary>How many sessions of the account are open now.</summary>
    public int Sessions { get; init; }
}

/// <summary>
/// The operator's administration of accounts (design 12, section 6.13; received from Prism-RAG's FR-ADM-001 and made Studio's): every account
/// with its workspaces; disabling and enabling one; ending its sessions; deleting it; and making it an operator or no longer one. The deployment
/// keeps an active operator, and an operator does none of the changes that would lock them out to their own account. A deletion follows the one an
/// identity provider asks over SCIM: the account stops at once, and <see cref="UserDeleted"/>, written in the same transaction, starts the erasure
/// of the person in each of their workspaces; an account that is the only owner of a workspace is refused first.
/// </summary>
internal sealed class AccountAdministration(IdentityDbContext context, UnitOfWork<IdentityDbContext> unit, IAccountWorkspaces workspaces, TimeProvider timeProvider)
{
    /// <summary>The page size when none is asked.</summary>
    public const int DefaultPage = 50;

    /// <summary>The largest page.</summary>
    public const int MaximumPage = 200;

    /// <summary>An operator asked to change their own account in a way that would lock them out.</summary>
    public static Error OwnAccount { get; } = Error.Conflict(IdentityErrorCodes.OwnAccount, "This is your own account: another operator makes this change.");

    /// <summary>A page of accounts, by name: those whose name or address holds the text searched, in the state asked; without a state, every
    /// account that is not deleted.</summary>
    public async Task<Kernel.Result<Page<AdminUserView>>> ListAsync(string? search, string? state, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var users = context.Users.AsNoTracking();
        switch (state)
        {
            case null or "":
                users = users.Where(user => user.Status != UserStatus.Deleted);
                break;
            case "active":
                users = users.Where(user => user.Status == UserStatus.Active);
                break;
            case "disabled":
                users = users.Where(user => user.Status == UserStatus.Disabled);
                break;
            case "deleted":
                users = users.Where(user => user.Status == UserStatus.Deleted);
                break;
            default:
                return Invalid("state", "A state is active, disabled or deleted.");
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = Contains(search);
            users = users.Where(user => EF.Functions.ILike(user.Email, pattern) || EF.Functions.ILike(user.DisplayName, pattern));
        }

        var offset = 0;
        if (!string.IsNullOrEmpty(cursor) && !TryOffset(cursor, out offset))
        {
            return Invalid("cursor", "cursor is the nextCursor of a page of this list.");
        }

        var size = Math.Clamp(limit ?? DefaultPage, 1, MaximumPage);
        var total = await users.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var page = await users.OrderBy(user => user.DisplayName).ThenBy(user => user.Email).Skip(offset).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var views = await ViewsAsync([.. page.Take(size)], cancellationToken).ConfigureAwait(false);
        return new Page<AdminUserView>(views, page.Count > size ? Cursor(offset + size) : null, total);
    }

    /// <summary>One account, whatever its state.</summary>
    public async Task<Kernel.Result<AdminUserView>> GetAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        return user is null ? IdentityErrors.UserNotFound : (await ViewsAsync([user], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Stops an account signing in and ends its sessions; never the operator's own, nor the last active operator's.</summary>
    public async Task<Kernel.Result<bool>> DisableAsync(UserId id, UserId by, CancellationToken cancellationToken)
    {
        if (id == by)
        {
            return OwnAccount;
        }

        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.Status == UserStatus.Disabled)
        {
            return true;
        }

        if (user.IsPlatformAdmin && !await UserAdministration.AnotherAdministratorAsync(context, user.Id, cancellationToken).ConfigureAwait(false))
        {
            return UserAdministration.LastPlatformAdmin;
        }

        user.Disable();
        await UserAdministration.EndSessionsAsync(context, user.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lets a disabled account sign in again.</summary>
    public async Task<Kernel.Result<bool>> EnableAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.Status == UserStatus.Disabled)
        {
            user.Enable();
        }

        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends every session of an account, on every host: the next request of each is refused. The account may sign in again.</summary>
    public async Task<Kernel.Result<bool>> EndSessionsAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        await UserAdministration.EndSessionsAsync(context, user.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes an account an operator, or no longer one; never the operator's own account no longer one, nor the last active operator's.
    /// A session carries whether its person is an operator from the sign-in that opened it, so the account's sessions end either way and it
    /// signs in again as what it now is.</summary>
    public async Task<Kernel.Result<bool>> SetOperatorAsync(UserId id, UserId by, bool isOperator, CancellationToken cancellationToken)
    {
        if (!isOperator && id == by)
        {
            return OwnAccount;
        }

        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.IsPlatformAdmin == isOperator)
        {
            return true;
        }

        if (!isOperator && !await UserAdministration.AnotherAdministratorAsync(context, user.Id, cancellationToken).ConfigureAwait(false))
        {
            return UserAdministration.LastPlatformAdmin;
        }

        user.SetPlatformAdmin(isOperator);
        await UserAdministration.EndSessionsAsync(context, user.Id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the operator may reset the account's second factors: not their own, which they manage in their own account.</summary>
    public static Kernel.Result<bool> MayResetMfa(UserId id, UserId by) => id == by ? OwnAccount : true;

    /// <summary>Deletes an account, as an identity provider's deletion over SCIM does: it is marked deleted, which every sign-in refuses, its
    /// sessions end, and <see cref="UserDeleted"/> is written in the same transaction. Never the operator's own account, the last active
    /// operator's, nor one that is the only owner of a workspace: another member is made its owner, or the workspace deleted, first.</summary>
    public async Task<Kernel.Result<bool>> DeleteAsync(UserId id, UserId by, CancellationToken cancellationToken)
    {
        if (id == by)
        {
            return OwnAccount;
        }

        if (!await context.Users.AnyAsync(candidate => candidate.Id == id && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false))
        {
            return IdentityErrors.UserNotFound;
        }

        var owned = await workspaces.OwnedAloneAsync(id.Value, cancellationToken).ConfigureAwait(false);
        if (owned.Count > 0)
        {
            return Error.Conflict(IdentityErrorCodes.OwnsWorkspaces,
                $"The account is the only owner of {string.Join(", ", owned.Select(name => $"\"{name}\""))}. Make another member the owner of each, or delete them, first.");
        }

        var now = timeProvider.GetUtcNow();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await UserAdministration.DeleteAsync(context, id, now, cancellationToken).ConfigureAwait(false);
        if (deleted.IsFailure)
        {
            return deleted.Error;
        }

        await IdentityEvents.UserDeletedAsync(context, id, now, cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    // A field of the list's query that is not valid, with Studio's code of a validation (L09, section 6).
    private static ValidationError Invalid(string field, string message) => new([new KeyValuePair<string, string>(field, message)], "studio.validation", message);

    // An account that is not deleted, to change.
    private Task<User?> LoadAsync(UserId id, CancellationToken cancellationToken) =>
        context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.Status != UserStatus.Deleted, cancellationToken);

    private async Task<Kernel.Result<bool>> SaveAsync(CancellationToken cancellationToken)
    {
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : true;
    }

    // The accounts of a page with what the list shows of each, read once for the page: their passkeys, open sessions, provisioning links and
    // workspaces.
    private async Task<IReadOnlyList<AdminUserView>> ViewsAsync(IReadOnlyList<User> users, CancellationToken cancellationToken)
    {
        if (users.Count == 0)
        {
            return [];
        }

        var ids = users.Select(user => user.Id).ToList();
        var now = timeProvider.GetUtcNow();
        var passkeys = (await context.Passkeys.AsNoTracking().Where(passkey => ids.Contains(passkey.UserId)).Select(passkey => passkey.UserId)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var sessions = (await context.Sessions.AsNoTracking()
                .Where(session => ids.Contains(session.UserId) && session.RevokedAt == null && session.ExpiresAt > now && session.AbsoluteExpiresAt > now)
                .Select(session => session.UserId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(user => user).ToDictionary(group => group.Key, group => group.Count());
        var provisioned = (await context.ProvisionedUsers.AsNoTracking().Where(link => ids.Contains(link.UserId)).Select(link => link.UserId)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var memberships = await workspaces.OfAsync([.. ids.Select(id => id.Value)], cancellationToken).ConfigureAwait(false);
        return [.. users.Select(user => new AdminUserView(
            user.Id.Value,
            user.DisplayName,
            user.Email,
            user.Status switch
            {
                UserStatus.Active => "active",
                UserStatus.Disabled => "disabled",
                _ => "deleted",
            },
            user.IsPlatformAdmin,
            Mfa(user, passkeys.Contains(user.Id)),
            user.CreatedAt,
            memberships.TryGetValue(user.Id.Value, out var theirs) ? theirs : [])
        {
            LastSignInAt = user.LastSignInAt,
            EmailConfirmed = user.EmailConfirmed,
            Provisioned = provisioned.Contains(user.Id),
            Sessions = sessions.GetValueOrDefault(user.Id),
        })];
    }

    // As MfaService.MethodsAsync, with the passkeys of the page read once.
    private static MfaSummary Mfa(User user, bool passkey)
    {
        var methods = new List<string>();
        if (user.Mfa.TotpEnabled)
        {
            methods.Add(SecondFactorMethods.Totp);
        }

        if (passkey)
        {
            methods.Add(SecondFactorMethods.Passkey);
        }

        if (methods.Count > 0 && user.Mfa.RecoveryCodes.Count > 0)
        {
            methods.Add("recovery");
        }

        return new MfaSummary(methods.Count > 0, methods);
    }

    // A pattern of ILIKE that finds the text anywhere, its wildcards taken literally.
    private static string Contains(string text) =>
        $"%{text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";

    // A cursor holds the offset of its page: the list is an operator's, short, and ordered by name.
    private static string Cursor(int offset) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes("at:" + offset.ToString(CultureInfo.InvariantCulture)));

    private static bool TryOffset(string cursor, out int offset)
    {
        offset = 0;
        if (!Base64Url.IsValid(cursor))
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor));
        return text.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(text.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out offset);
    }
}

/// <summary>No workspaces, until the Workspaces module answers.</summary>
internal sealed class NoAccountWorkspaces : IAccountWorkspaces
{
    public ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<UserWorkspace>>> OfAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<UserWorkspace>>>(new Dictionary<Guid, IReadOnlyList<UserWorkspace>>());

    public ValueTask<IReadOnlyList<string>> OwnedAloneAsync(Guid user, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<string>>([]);

    public ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>> RolesOfGroupsAsync(IReadOnlyCollection<Guid> groups, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>>(new Dictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>());
}
