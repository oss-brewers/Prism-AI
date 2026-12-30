using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>The end of an account's deletion (FR-ID-042; T11.6): once the person is erased in each of their workspaces, the row of the deleted
/// account is erased as <see cref="User.Erase"/> does, with what else names the person (their sessions, tokens, sign-ins with an identity
/// provider, passkeys, authenticator secret, provisioning link and group memberships), in one transaction. The address is free to register
/// again; the identifier stays. An account that is not deleted is left alone, so that an administrator's request to delete a member's data in one
/// workspace never touches the account.</summary>
internal sealed class AccountErasure(IServiceScopeFactory scopes, TimeProvider time) : IDeletedAccounts
{
    /// <inheritdoc />
    public async ValueTask<bool> EraseAsync(Guid user, CancellationToken cancellationToken)
    {
        // The worker that asks is no request: the context is a scope of its own.
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var id = new UserId(user);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var account = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.Status == UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        if (account is null || account.Email == User.ErasedEmail(account.Id))
        {
            return false;
        }

        await context.Sessions.Where(session => session.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Tokens.Where(token => token.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Logins.Where(login => login.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Passkeys.Where(passkey => passkey.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.ProvisionedUsers.Where(link => link.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.GroupMembers.Where(member => member.UserId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        // The authenticator app's secret leaves the secret store with the second factors.
        var secrets = scope.ServiceProvider.GetService<ISecretStore>();
        foreach (var reference in account.ClearMfa())
        {
            if (secrets is not null)
            {
                await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
            }
        }

        account.Erase(time.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
