using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Completions;

/// <summary>
/// The completions for the hosts' other surfaces (<see cref="IAssistantCompletionService"/>): an answer started through
/// <see cref="CompletionService"/>, as the completion route starts it, and the caller's own assistants.
/// </summary>
internal sealed class AssistantCompletionService(CompletionService completions, ConversationsDbContext context, IWorkspaceContext caller) : IAssistantCompletionService
{
    public async Task<Result<ICompletionStream>> StartAsync(WorkspaceId workspace, AssistantId assistant, CompletionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = await completions.StartAsync(new CompletionCommand(workspace, assistant, request), cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error;
        }

        // The run has started: its start is known.
        var begun = await started.Value.Started.ConfigureAwait(false);
        return new Stream(started.Value, begun.Value.Message);
    }

    public async Task<IReadOnlyList<AssistantSummary>> ListAssistantsAsync(CancellationToken cancellationToken) =>
        caller.User is { } user
            ? await context.Assistants.AsNoTracking().Live().Where(assistant => assistant.OwnerUserId == user).OrderBy(assistant => assistant.Name).ThenBy(assistant => assistant.Id)
                .Select(assistant => new AssistantSummary(assistant.Id, assistant.Name, assistant.Description, assistant.CreatedAt)).ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];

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
