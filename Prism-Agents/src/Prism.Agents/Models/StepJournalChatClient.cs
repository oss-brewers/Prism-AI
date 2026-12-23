using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Models;

/// <summary>A step's model response as the chain records it: the response, what the call reported, and when it started and was complete.</summary>
/// <param name="Response">The response, whole or assembled from the stream.</param>
/// <param name="Report">What the call reported: the model that answered, the attempts, the usage and cost.</param>
/// <param name="StartedAt">When the call started.</param>
/// <param name="RespondedAt">When the response was complete.</param>
internal sealed record StepModelResponse(ChatResponse Response, ModelCallReport Report, DateTimeOffset StartedAt, DateTimeOffset RespondedAt);

/// <summary>Where <see cref="StepJournalChatClient"/> finds and records a step's response: the seam that the stepper of WP-1.5 implements over
/// <c>IStepJournal</c> (T1), with the screening of the response's calls.</summary>
internal interface IStepResponseJournal
{
    /// <summary>The response recorded for the step in flight, as a new object, or null when none is recorded.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The response, or null.</returns>
    ValueTask<ChatResponse?> FindAsync(RunModelContext context, CancellationToken ct);

    /// <summary>Records the response of the step in flight. It is durable when the task completes, and nothing acts on the response before.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="response">The response.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the response is recorded.</returns>
    ValueTask RecordAsync(RunModelContext context, StepModelResponse response, CancellationToken ct);
}

/// <summary>Decorator 2 of the model chain (design 04, section 5.3; design 05, section 2; STA-13), beneath the framework's function-invoking
/// client: it journals the model's response before anything acts on it. A step whose response is recorded is answered from the journal, and
/// reaches neither the budget nor the gateway: it reserves nothing, asks for no client and makes no usage record. Otherwise it passes the
/// request down and records the response when it is complete; in a stream, each update is forwarded the moment it arrives, and the response is
/// recorded when the stream ends, which is before the function-invoking client invokes anything.</summary>
/// <remarks>The barrier that answers a second request of one segment (design 04, section 5.6) is the stepper's, WP-1.5.</remarks>
internal sealed class StepJournalChatClient(IChatClient inner, RunModelContext context, IStepResponseJournal journal) : DelegatingChatClient(inner)
{
    /// <summary>The client beneath: the context strategy.</summary>
    internal IChatClient Inner => InnerClient;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (await journal.FindAsync(context, cancellationToken) is { } recorded)
        {
            return recorded;
        }

        var started = context.Now();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        await journal.RecordAsync(context, new StepModelResponse(response, StepUsageReader.Read(response), started, context.Now()), cancellationToken);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (await journal.FindAsync(context, cancellationToken) is { } recorded)
        {
            foreach (var update in recorded.ToChatResponseUpdates())
            {
                yield return update;
            }

            yield break;
        }

        var started = context.Now();
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
            updates.Add(update);
        }

        var response = updates.ToChatResponse();
        await journal.RecordAsync(context, new StepModelResponse(response, StepUsageReader.Read(response), started, context.Now()), cancellationToken);
    }
}
