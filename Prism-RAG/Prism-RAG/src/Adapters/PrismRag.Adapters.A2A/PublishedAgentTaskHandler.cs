using System.Text;
using A2A;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Extensions.AI;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters.A2A;

/// <summary>
/// Answers each A2A message with a task (FR-API-021): submitted, working, the answer as its artifact (in chunks when the
/// client streams), then completed; <c>input-required</c> when the run waits for a person, with a message that says what
/// it waits for; failed with the run's reason when it fails; cancelled when the client cancels. The messages of one A2A
/// context continue one session of the caller's, kept by the hosting agent under the context id. The framework's own
/// handler offers tasks only behind the hosting's internal registration at the pinned version, so the adapter has its
/// own, on the protocol library's public types.
/// </summary>
internal sealed class PublishedAgentTaskHandler(AIHostAgent host) : IAgentHandler
{
    /// <summary>The name of the artifact that holds the answer.</summary>
    public const string ArtifactName = "answer";

    /// <inheritdoc />
    public async Task ExecuteAsync(RequestContext context, AgentEventQueue eventQueue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(eventQueue);
        var contextId = context.ContextId ?? IdFactory.System.NewGuid().ToString("N");
        var updater = new TaskUpdater(eventQueue, context.TaskId, contextId);
        var question = context.UserText;
        if (string.IsNullOrWhiteSpace(question))
        {
            await updater.SubmitAsync(null, cancellationToken).ConfigureAwait(false);
            await updater.RejectAsync(Reply(updater, "A message to the agent holds its question as a text part."), null, cancellationToken).ConfigureAwait(false);
            return;
        }

        var session = await host.GetOrCreateSessionAsync(contextId, cancellationToken).ConfigureAwait(false);
        var artifactId = "answer-" + IdFactory.System.NewGuid().ToString("N");
        var answer = new StringBuilder();
        string? waiting = null;
        var streamed = false;
        await updater.SubmitAsync(null, cancellationToken).ConfigureAwait(false);
        await updater.StartWorkAsync(null, null, cancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var update in host.RunStreamingAsync([new ChatMessage(ChatRole.User, question)], session, null, cancellationToken).ConfigureAwait(false))
            {
                if (update.AdditionalProperties?.ContainsKey(PublishedAgent.PendingRequestProperty) == true)
                {
                    waiting = update.Text;
                    continue;
                }

                if (update.Text is not { Length: > 0 } text)
                {
                    continue;
                }

                if (context.StreamingResponse)
                {
                    await updater.AddArtifactAsync([Part.FromText(text)], artifactId, ArtifactName, null, lastChunk: false, append: streamed, null, cancellationToken).ConfigureAwait(false);
                    streamed = true;
                }
                else
                {
                    answer.Append(text);
                }
            }

            if (answer.Length > 0)
            {
                await updater.AddArtifactAsync([Part.FromText(answer.ToString())], artifactId, ArtifactName, null, lastChunk: true, append: false, null, cancellationToken).ConfigureAwait(false);
            }

            if (waiting is not null)
            {
                await updater.RequireInputAsync(Reply(updater, waiting), null, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await updater.CompleteAsync(null, null, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (PublishedAgentException failure)
        {
            await updater.FailAsync(Reply(updater, failure.Message), null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await updater.CancelAsync(null, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await host.SaveSessionAsync(contextId, session, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task CancelAsync(RequestContext context, AgentEventQueue eventQueue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await new TaskUpdater(eventQueue, context.TaskId, context.ContextId ?? string.Empty).CancelAsync(null, cancellationToken).ConfigureAwait(false);
    }

    private static Message Reply(TaskUpdater updater, string text) => new()
    {
        MessageId = IdFactory.System.NewGuid().ToString("N"),
        ContextId = updater.ContextId,
        TaskId = updater.TaskId,
        Role = Role.Agent,
        Parts = [Part.FromText(text)],
    };
}
