using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Agents.Tools.Results;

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

    /// <summary>The options of the step's model call as the model is to receive them: the step's tools, narrowed by the agent's selector
    /// (design 06, section 6; WP-2.5). Asked only for a step whose response is not recorded, just before the model is called; a replayed step
    /// reaches no model and never asks. By default the options are unchanged.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="messages">The messages the model is about to be sent.</param>
    /// <param name="options">The options.</param>
    /// <param name="ct">Cancels the selection.</param>
    /// <returns>The options to send.</returns>
    ValueTask<ChatOptions?> OfferAsync(RunModelContext context, IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct) => ValueTask.FromResult(options);
}

/// <summary>Decorator 2 of the model chain (design 04, section 5.3; design 05, section 2; STA-13), beneath the framework's function-invoking
/// client: it journals the model's response before anything acts on it. A step whose response is recorded is answered from the journal, and
/// reaches neither the budget nor the gateway: it reserves nothing, asks for no client and makes no usage record. Otherwise it passes the
/// request down and records the response when it is complete; in a stream, each update is forwarded the moment it arrives, and the response is
/// recorded when the stream ends, which is before the function-invoking client invokes anything. Each update of a call that reaches a model
/// is handed to <see cref="RunModelContext.OnUpdate"/> as it arrives, so that its deltas reach the caller unbuffered; a replayed response emits
/// none. The request a model is sent has every tool result in its data block (<see cref="ResultDelimiter"/>, WP-2.4).</summary>
/// <remarks>The barrier that answers a second request of one segment (design 04, section 5.6) is the stepper's, WP-1.5.</remarks>
internal sealed class StepJournalChatClient(IChatClient inner, RunModelContext context, IStepResponseJournal journal) : DelegatingChatClient(inner)
{
    /// <summary>The client beneath: the context strategy.</summary>
    internal IChatClient Inner => InnerClient;

    /// <summary>Answers the activity source of Prism-Agents, so that the function-invoking client above emits each tool call's span under it
    /// (design 11, section 2; WP-8.1). It answers nothing about content: the tool pipeline puts content on the span, redacted, when the policy
    /// allows (design 11, section 5).</summary>
    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(System.Diagnostics.ActivitySource) && serviceKey is null ? Diagnostics.PrismAgentsTelemetry.ActivitySource : base.GetService(serviceType, serviceKey);

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Diagnostics.AgentSpans.TagAgentSpan(context.Tenant, context.Run, context.Session, context.Step);
        if (await journal.FindAsync(context, cancellationToken) is { } recorded)
        {
            return recorded;
        }

        // Every tool result reaches the model as data, in its block (design 06, section 5; WP-2.4); the history keeps the result itself.
        messages = ResultDelimiter.Delimit(messages, context.Agent);
        options = await journal.OfferAsync(context, messages, options, cancellationToken);
        var started = context.Now();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        await journal.RecordAsync(context, new StepModelResponse(response, StepUsageReader.Read(response), started, context.Now()), cancellationToken);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Diagnostics.AgentSpans.TagAgentSpan(context.Tenant, context.Run, context.Session, context.Step);
        if (await journal.FindAsync(context, cancellationToken) is { } recorded)
        {
            foreach (var update in recorded.ToChatResponseUpdates())
            {
                yield return update;
            }

            yield break;
        }

        // Every tool result reaches the model as data, in its block (design 06, section 5; WP-2.4); the history keeps the result itself.
        messages = ResultDelimiter.Delimit(messages, context.Agent);
        options = await journal.OfferAsync(context, messages, options, cancellationToken);
        var started = context.Now();
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            if (context.OnUpdate is { } sink)
            {
                await sink(update, cancellationToken);
            }

            yield return update;
            updates.Add(update);
        }

        var response = updates.ToChatResponse();
        await journal.RecordAsync(context, new StepModelResponse(response, StepUsageReader.Read(response), started, context.Now()), cancellationToken);
    }
}
