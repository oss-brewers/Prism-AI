using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>The signed-in user deletes their account (FR-ID-042), confirming with their address and, if they have one, their password.</summary>
internal sealed record DeleteAccountCommand(UserId User, string Email, string? Password) : ICommand<bool>;

/// <summary>
/// Deletes the caller's account (FR-ID-042). Workspaces the user owns besides the personal one must be transferred or
/// deleted first. The account stops at once: it is marked deleted, which every check of an active principal refuses,
/// and its sessions end; the deletion job then removes its personal data.
/// </summary>
internal sealed class DeleteAccountHandler(IdentityDbContext context, IPasswordHasher hasher, IJobScheduler jobs, TimeProvider timeProvider) : ICommandHandler<DeleteAccountCommand, bool>
{
    private static Error Unconfirmed => new ValidationError([new("email", "Type your email address, and your password if you have one, to confirm.")], IdentityErrorCodes.DeletionUnconfirmed);

    public async Task<Result<bool>> HandleAsync(DeleteAccountCommand command, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == command.User && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var typed = EmailAddress.Normalise(command.Email);
        if (typed.IsFailure || typed.Value != user.Email
            || (user.PasswordHash is { } hash && hasher.Verify(hash, command.Password ?? string.Empty) == PasswordCheck.Failed))
        {
            return Unconfirmed;
        }

        var owned = await AccountDeletion.OwnedWorkspacesAsync(context, user.Id, cancellationToken).ConfigureAwait(false);
        if (owned.Count > 0)
        {
            return Error.Conflict(IdentityErrorCodes.OwnsWorkspaces, $"You own {string.Join(", ", owned.Select(name => $"\"{name}\""))}. Transfer or delete them first.");
        }

        var now = timeProvider.GetUtcNow();
        user.MarkDeleted();
        await foreach (var session in context.Sessions.Where(session => session.UserId == user.Id && session.RevokedAt == null).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            session.Revoke(now);
        }

        jobs.Schedule(context, AccountDeletionJob.Envelope(user.Id, new IdFactory(timeProvider)));
        return true;
    }
}

/// <summary>What the deletion of an account and of a workspace share.</summary>
internal static class AccountDeletion
{
    /// <summary>The names of the live workspaces the user owns besides their personal one.</summary>
    public static async Task<IReadOnlyList<string>> OwnedWorkspacesAsync(IdentityDbContext context, UserId user, CancellationToken cancellationToken) =>
        await context.Workspaces.Where(workspace => workspace.OwnerUserId == user && !workspace.IsPersonal && workspace.DeletedAt == null)
            .OrderBy(workspace => workspace.Name).Select(workspace => workspace.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>The removal of a deleted account's personal data.</summary>
internal sealed record AccountDeletionJob(UserId User) : IJobPayload<AccountDeletionJob>
{
    /// <summary>
    /// The queue the job runs in: the one the ingestion workers serve, as every deployment runs them, and as they also
    /// remove the index records and blobs of the personal workspace that goes with the account.
    /// </summary>
    public const string Queue = "ingestion";

    private const string UserKey = "user";

    public static string JobType => "identity.account_deletion";

    public static AccountDeletionJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new AccountDeletionJob(UserId.Parse(envelope.Routing[UserKey]));
    }

    public static JobEnvelope Envelope(UserId user, IdFactory ids) => new()
    {
        JobId = ids.NewGuid().ToString("N"),
        Queue = Queue,
        JobType = JobType,
        Routing = new Dictionary<string, string> { [UserKey] = user.ToString() },
    };
}

/// <summary>
/// Removes a deleted account's personal data (FR-ID-042), in steps that can each run again: the personal workspace is
/// deleted, as any workspace is; the user leaves every other workspace; their keys, sessions, emailed tokens, external
/// logins, second factors, provisioning link, group memberships and the invitations sent to their address go; the row keeps only the id and an address in no one's use, so
/// that the real address can register again; the dispatched registration event, which carried the address, is removed;
/// and <see cref="UserDeleted"/> tells the other modules to remove or anonymise what they keep of the user.
/// </summary>
internal sealed class AccountDeletionJobHandler(IdentityDbContext context, IJobScheduler jobs, IServiceProvider services, TimeProvider timeProvider) : IJobHandler<AccountDeletionJob>
{
    public async Task<JobOutcome> HandleAsync(AccountDeletionJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == payload.User, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return JobOutcome.Completed;
        }

        if (user.Status != UserStatus.Deleted)
        {
            return JobOutcome.Fail($"The user {payload.User} is not deleted; only a deleted account's data is removed.");
        }

        // A workspace handed to the user after they asked is not deleted with them: an operator decides.
        var owned = await AccountDeletion.OwnedWorkspacesAsync(context, user.Id, cancellationToken).ConfigureAwait(false);
        if (owned.Count > 0)
        {
            return JobOutcome.Fail($"The deleted user {payload.User} owns workspaces again: {string.Join(", ", owned)}. Transfer or delete them, then re-drive the job.");
        }

        var now = timeProvider.GetUtcNow();
        var ids = new IdFactory(timeProvider);
        var workspaces = await context.Workspaces.Include(workspace => workspace.Members).Include(workspace => workspace.Invitations).AsSplitQuery()
            .Where(workspace => workspace.DeletedAt == null && workspace.Members.Any(member => member.UserId == user.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var workspace in workspaces)
        {
            if (workspace.IsPersonal && workspace.OwnerUserId == user.Id)
            {
                var deleted = workspace.Delete(ownerHasAnotherWorkspace: true, now);
                if (deleted.IsSuccess)
                {
                    jobs.Schedule(context, WorkspaceDeletionJob.Envelope(workspace.Id, user.Id, ids));
                }
            }
            else
            {
                workspace.Remove(user.Id, now);
            }
        }

        await context.ApiKeys.Where(key => key.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Sessions.Where(session => session.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Tokens.Where(token => token.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Logins.Where(login => login.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        // The second factors (FR-ID-005), the provisioning link and the group memberships (FR-ID-007) go too; the
        // authenticator app's secret leaves the secret store.
        await context.Passkeys.Where(passkey => passkey.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.ProvisionedUsers.Where(link => link.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.GroupMembers.Where(member => member.UserId == user.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var secrets = services.GetService<ISecretStore>();
        foreach (var reference in user.ClearMfa())
        {
            if (secrets is not null)
            {
                await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
            }
        }

        if (user.Email != User.ErasedEmail(user.Id))
        {
            var address = user.Email;
            await context.Invitations.Where(invitation => invitation.Email == address).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            user.Erase(now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // The registration event carried the address and the name; once delivered it is only a record, and it goes.
        await context.Database.ExecuteSqlAsync(
            $"DELETE FROM outbox_messages WHERE type = {UserRegistered.EventType} AND dispatched_at IS NOT NULL AND payload ->> 'userId' = {user.Id.ToString()}",
            cancellationToken).ConfigureAwait(false);
        await AuditTrail.AppendSuccessAsync(services, "account.deletion_completed", null, user.Id, "user", user.Id.ToString(), null, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }
}

/// <summary>The removal of a deleted workspace's data.</summary>
internal sealed record WorkspaceDeletionJob(WorkspaceId Workspace, UserId? RequestedBy) : IJobPayload<WorkspaceDeletionJob>
{
    /// <summary>The queue the job runs in: the one the ingestion workers serve, as they own the index records and blobs it removes.</summary>
    public const string Queue = "ingestion";

    private const string RequestedByKey = "requestedBy";

    public static string JobType => "identity.workspace_deletion";

    public static WorkspaceDeletionJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new WorkspaceDeletionJob(
            envelope.Workspace.GetValueOrDefault(),
            envelope.Routing.TryGetValue(RequestedByKey, out var user) && UserId.TryParse(user, out var parsed) ? parsed : null);
    }

    public static JobEnvelope Envelope(WorkspaceId workspace, UserId? requestedBy, IdFactory ids) => new()
    {
        JobId = ids.NewGuid().ToString("N"),
        Queue = Queue,
        JobType = JobType,
        // The job runs in the workspace's own scope, so that each step sees that workspace and no other.
        Workspace = workspace,
        FairShareKey = workspace.ToString(),
        Routing = requestedBy is { } user ? new Dictionary<string, string> { [RequestedByKey] = user.ToString() } : new Dictionary<string, string>(),
    };
}

/// <summary>
/// Removes a deleted workspace's data (design document 02, section 11; NFR-PRIV-003): the index records of its datasets
/// and memories by their scope, through each module's <see cref="IWorkspaceDataEraser"/>; its blobs by their prefix;
/// its rows by <c>workspace_id</c>, in every table with the workspace policy; then its keys, embed tokens, invitations
/// and row here; and records the completion in the audit log. Each step can run again, so a deletion that stopped half
/// way finishes on its next attempt.
/// </summary>
internal sealed class WorkspaceDeletionJobHandler(
    IdentityDbContext context,
    IEnumerable<IWorkspaceDataEraser> erasers,
    IBlobStore blobs,
    WorkspaceRowEraser rows,
    IServiceProvider services) : IJobHandler<WorkspaceDeletionJob>
{
    public async Task<JobOutcome> HandleAsync(WorkspaceDeletionJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var workspace = await context.Workspaces.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == payload.Workspace, cancellationToken).ConfigureAwait(false);
        if (workspace is null)
        {
            return JobOutcome.Completed;
        }

        if (workspace.DeletedAt is null)
        {
            return JobOutcome.Fail($"The workspace {payload.Workspace} is not deleted; only a deleted workspace's data is removed.");
        }

        foreach (var eraser in erasers)
        {
            await eraser.EraseAsync(payload.Workspace, cancellationToken).ConfigureAwait(false);
        }

        var removedBlobs = 0;
        await foreach (var blob in blobs.ListAsync(BlobPrefix.ForWorkspace(payload.Workspace), cancellationToken).ConfigureAwait(false))
        {
            removedBlobs += await blobs.DeleteAsync(blob.Key, cancellationToken).ConfigureAwait(false) ? 1 : 0;
        }

        var removedRows = await rows.EraseAsync(payload.Workspace, cancellationToken).ConfigureAwait(false);
        await context.ApiKeys.Where(key => key.WorkspaceId == payload.Workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.EmbedTokens.Where(token => token.WorkspaceId == payload.Workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Invitations.Where(invitation => invitation.WorkspaceId == payload.Workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Memberships.Where(member => member.WorkspaceId == payload.Workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Workspaces.Where(candidate => candidate.Id == payload.Workspace).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await AuditTrail.AppendSuccessAsync(
            services,
            "workspace.deletion_completed",
            payload.Workspace,
            payload.RequestedBy,
            "workspace",
            payload.Workspace.ToString(),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["rows"] = removedRows.Values.Sum().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["blobs"] = removedBlobs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["erasers"] = string.Join(",", erasers.Select(eraser => eraser.Name)),
            },
            cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }
}
