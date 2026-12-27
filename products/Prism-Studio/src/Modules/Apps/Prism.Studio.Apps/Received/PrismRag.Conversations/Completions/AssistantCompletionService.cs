using PrismRag.Abstractions.Access;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Endpoints;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Completions;

/// <summary>
/// The completions for the hosts' other surfaces (<see cref="IAssistantCompletionService"/>): an answer started through
/// <see cref="CompletionService"/>, as the completion route starts it, and the caller's own assistants. The permission
/// service decides on the assistant as the completion route's filter does, so that a key limited to some resources
/// (FR-ID-030) neither answers with nor lists an assistant outside them.
/// </summary>
internal sealed class AssistantCompletionService(CompletionService completions, ConversationsDbContext context, IWorkspaceContext caller, IPermissionService permissions) : IAssistantCompletionService
{
    public async Task<Result<ICompletionStream>> StartAsync(WorkspaceId workspace, AssistantId assistant, CompletionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var found = await context.Assistants.AsNoTracking().Live().Where(candidate => candidate.Id == assistant)
            .Select(candidate => new { candidate.WorkspaceId, candidate.OwnerUserId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null || !await AllowedAsync(found.WorkspaceId, assistant, found.OwnerUserId, cancellationToken).ConfigureAwait(false))
        {
            return Assistants.NotFound;
        }

        var started = await completions.StartAsync(new CompletionCommand(workspace, assistant, request), cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error;
        }

        // The run has started: its start is known.
        var begun = await started.Value.Started.ConfigureAwait(false);
        return new Stream(started.Value, begun.Value.Message);
    }

    public async Task<IReadOnlyList<AssistantSummary>> ListAssistantsAsync(CancellationToken cancellationToken)
    {
        if (caller.User is not { } user)
        {
            return [];
        }

        var own = await context.Assistants.AsNoTracking().Live().Where(assistant => assistant.OwnerUserId == user).OrderBy(assistant => assistant.Name).ThenBy(assistant => assistant.Id)
            .Select(assistant => new { assistant.WorkspaceId, Summary = new AssistantSummary(assistant.Id, assistant.Name, assistant.Description, assistant.CreatedAt) }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var listed = new List<AssistantSummary>(own.Count);
        foreach (var assistant in own)
        {
            if (await AllowedAsync(assistant.WorkspaceId, assistant.Summary.Id, user, cancellationToken).ConfigureAwait(false))
            {
                listed.Add(assistant.Summary);
            }
        }

        return listed;
    }

    // The decision the completion route's filter takes: the assistant as its resolver gives it, with the chat scope.
    private async Task<bool> AllowedAsync(WorkspaceId workspace, AssistantId assistant, UserId owner, CancellationToken cancellationToken) =>
        await permissions.DecideAsync(Permission.Read, new ResourceRef(workspace, ConversationsResources.Assistant, assistant.ToString(), owner, SharingScope.Private), ConversationsEndpointModule.ChatScope, cancellationToken).ConfigureAwait(false) == PermissionDecision.Allow;

    /// <summary>A run seen through the contract: its events with their data read back.</summary>
    private sealed class Stream(CompletionRun run, Guid message) : ICompletionStream
    {
        public ConversationId Conversation => run.Conversation;

        public Guid Message => message;

        public Task<Result<CompletionResponse>> Finished => run.Finished;

        public async IAsyncEnumerable<CompletionStreamItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var item in run.ReadAsync(0, cancellationToken).ConfigureAwait(false))
            {
                yield return new CompletionStreamItem(item.Id, item.Event, JsonSerializer.Deserialize<CompletionEvent>(item.Data, JsonSerializerOptions.Web)!);
            }
        }
    }
}
