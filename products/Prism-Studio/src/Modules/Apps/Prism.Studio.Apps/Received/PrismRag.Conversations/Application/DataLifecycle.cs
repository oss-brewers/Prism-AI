using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

/// <summary>The workspaces with assistants, deleted ones too: those that may have conversations or deleted assistants to purge.</summary>
internal static class AssistantWorkspaces
{
    public static async Task<IReadOnlyList<WorkspaceId>> ListAsync(IServiceScopeFactory scopes, SystemScope system, string reason, CancellationToken cancellationToken)
    {
        using (system.Begin(reason))
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ConversationsDbContext>().Assistants.AcrossWorkspaces()
                .Select(assistant => assistant.WorkspaceId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The retention of conversations (FR-ADM-012): a workspace's conversations whose last message, or whose start when none
/// came, is older than its period go with their messages. Unlimited unless the workspace or the platform sets a period.
/// </summary>
internal sealed class ConversationPurger(IServiceScopeFactory scopes, SystemScope system) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.Conversations;

    public string Name => "conversations";

    public Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        AssistantWorkspaces.ListAsync(scopes, system, "conversation retention: the workspaces with assistants", cancellationToken);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ConversationsDbContext>().Conversations
            .Where(conversation => (conversation.LastMessageAt ?? conversation.CreatedAt) < before)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Removes deleted assistants for good once a workspace's period for deleted resources is over (design document 02,
/// section 11), with their conversations and attachments, which the database removes with them.
/// </summary>
internal sealed class DeletedAssistantPurger(IServiceScopeFactory scopes, SystemScope system) : IRetentionPurger
{
    public RetentionCategory Category => RetentionCategory.SoftDeleted;

    public string Name => "conversations.deleted_assistants";

    public Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        AssistantWorkspaces.ListAsync(scopes, system, "deleted assistant retention: the workspaces with assistants", cancellationToken);

    public async Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ConversationsDbContext>().Assistants
            .Where(assistant => assistant.DeletedAt != null && assistant.DeletedAt < before)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The assistants and conversations of a workspace export (NFR-PRIV-004): <c>assistants/assistants.json</c> with each
/// assistant's settings, and <c>conversations/{conversationId}.json</c> with each conversation and its messages.
/// </summary>
internal sealed class ConversationExportContributor(ConversationsDbContext context) : IWorkspaceExportContributor
{
    public string Section => "assistants";

    public async Task<int> ExportAsync(WorkspaceId workspace, IWorkspaceExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var assistants = await context.Assistants.AsNoTracking().Live().OrderBy(assistant => assistant.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonAsync("assistants/assistants.json", assistants.Select(Assistants.ToDto).ToList(), cancellationToken).ConfigureAwait(false);
        var items = assistants.Count;
        var live = assistants.Select(assistant => assistant.Id).ToList();
        var conversations = await context.Conversations.AsNoTracking().Where(conversation => live.Contains(conversation.AssistantId))
            .OrderBy(conversation => conversation.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var conversation in conversations)
        {
            var messages = await context.Messages.AsNoTracking().Where(message => message.ConversationId == conversation.Id)
                .OrderBy(message => message.Seq).ToListAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteJsonAsync(
                $"conversations/{conversation.Id}.json",
                new { conversation = Conversations.ToDto(conversation), ownerUserId = conversation.OwnerUserId, externalUser = conversation.ExternalUser, messages = messages.Select(Conversations.ToDto).ToList() },
                cancellationToken).ConfigureAwait(false);
            items++;
        }

        return items;
    }
}
