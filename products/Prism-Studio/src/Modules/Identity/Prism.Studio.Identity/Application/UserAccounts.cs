using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;

/// <summary>What the second factors and SCIM need of the administration of users (received from Prism-RAG's, whose routes are the operator's and
/// come with T4.2): ending a user's sessions, and keeping an active operator.</summary>
internal static class UserAdministration
{
    /// <summary>The deployment keeps an active operator.</summary>
    public static Error LastPlatformAdmin { get; } = Error.Conflict(IdentityErrorCodes.LastPlatformAdmin, "The deployment must keep an active operator: make another user one first.");

    /// <summary>Whether an active operator other than the user would remain.</summary>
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

    /// <summary>Deletes a user an identity provider removed: their account is marked deleted and every session ends. Erasing what they
    /// left in the components is the privacy package's (T11.6); a workspace they own is the Workspaces module's to refuse (T4.2).</summary>
    public static async Task<Kernel.Result<bool>> DeleteAsync(IdentityDbContext context, UserId id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.IsPlatformAdmin && !await AnotherAdministratorAsync(context, user.Id, cancellationToken).ConfigureAwait(false))
        {
            return LastPlatformAdmin;
        }

        user.MarkDeleted();
        await EndSessionsAsync(context, user.Id, now, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
