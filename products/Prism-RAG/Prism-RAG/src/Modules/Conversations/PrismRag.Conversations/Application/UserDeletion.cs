using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;

namespace PrismRag.Conversations.Application;

/// <summary>
/// Removes a deleted user's chat (FR-ID-042, WP-9.1): their conversations with any assistant, with their messages, and
/// their assistants, which are private to them (FR-ID-023) and so of use to no one else, with the conversations and
/// attachments of those, in every workspace. A repeat of the event finds nothing left to remove. The work uses a context
/// of its own, whose connection opens inside the system scope: the consumer's context opened its connection, which
/// carries the scope to the row-level security policies, before the handler ran.
/// </summary>
internal sealed class DeletedUserChats(IServiceScopeFactory scopes, SystemScope system) : IIntegrationEventHandler<UserDeleted>
{
    /// <summary>The consumer's name, which its inbox records and its bus subscription carry.</summary>
    public const string Consumer = "conversations.user_deleted";

    public async Task<Result> HandleAsync(UserDeleted integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var user = integrationEvent.UserId;
        using (system.Begin("Removing the conversations and assistants of a deleted user in every workspace (FR-ID-042)"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ConversationsDbContext>();
            await context.Conversations.AcrossWorkspaces().Where(conversation => conversation.OwnerUserId == user).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Assistants.AcrossWorkspaces().Where(assistant => assistant.OwnerUserId == user).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
