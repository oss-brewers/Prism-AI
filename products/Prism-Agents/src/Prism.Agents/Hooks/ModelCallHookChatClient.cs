using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Agents.Models;

namespace Prism.Agents.Hooks;

/// <summary>The model-call hooks in the model chain (design 04, section 8), beneath <see cref="StepJournalChatClient"/>: a replayed step is
/// answered by the journal and never reaches them, and what they return is what the journal records. Before the call, the hooks may replace the
/// messages or the options, and each change is noted for the step's request manifest; after it, they may replace the response before it is
/// recorded. A veto, or a hook that fails, throws <see cref="HookVetoedException"/>, and the stepper ends the run with <c>hook.vetoed</c>. A
/// streamed call is gathered whole before the after-call hooks see it, so that the caller's deltas are those of the response that is
/// recorded; the chain holds this client only for an agent with model-call hooks.</summary>
internal sealed class ModelCallHookChatClient(IChatClient inner, RunModelContext context, HookPipeline hooks, IServiceProvider services, Action<string> noteChange)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var call = await BeforeAsync(messages, options, cancellationToken);
        var response = await base.GetResponseAsync(call.Messages, call.Options, cancellationToken);
        return await AfterAsync(call, response, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var call = await BeforeAsync(messages, options, cancellationToken);
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in base.GetStreamingResponseAsync(call.Messages, call.Options, cancellationToken))
        {
            updates.Add(update);
        }

        var response = updates.ToChatResponse();
        var reviewed = await AfterAsync(call, response, cancellationToken);
        foreach (var update in ReferenceEquals(reviewed, response) ? (IEnumerable<ChatResponseUpdate>)updates : reviewed.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    private async ValueTask<ModelCallHookContext> BeforeAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var call = new ModelCallHookContext
        {
            Tenant = context.Tenant,
            Run = context.Run,
            Agent = context.Agent,
            Step = context.Step,
            Messages = [.. messages],
            Options = options,
            Services = services,
        };
        var outcome = await hooks.BeforeModelCallAsync(call, ct);
        if (outcome.Veto is { } reason)
        {
            throw new HookVetoedException(reason);
        }

        foreach (var hook in outcome.ChangedBy)
        {
            noteChange(hook);
        }

        return outcome.Changed ? call with { Messages = outcome.Value.Messages, Options = outcome.Value.Options } : call;
    }

    private async ValueTask<ChatResponse> AfterAsync(ModelCallHookContext call, ChatResponse response, CancellationToken ct)
    {
        var outcome = await hooks.AfterModelCallAsync(call, response, ct);
        if (outcome.Veto is { } reason)
        {
            throw new HookVetoedException(reason);
        }

        return outcome.Changed && !ReferenceEquals(outcome.Value, response) ? Keep(response, outcome.Value) : response;
    }

    // A response a hook made keeps what the gateway reported with the model's: the usage and cost of the call, the model that answered, so that
    // the step's usage is the call's whatever the hook returned (design 05, section 6).
    private static ChatResponse Keep(ChatResponse original, ChatResponse replaced)
    {
        replaced.Usage ??= original.Usage;
        replaced.ModelId ??= original.ModelId;
        replaced.FinishReason ??= original.FinishReason;
        if (original.AdditionalProperties is { Count: > 0 } reported)
        {
            replaced.AdditionalProperties ??= [];
            foreach (var (key, value) in reported)
            {
                replaced.AdditionalProperties.TryAdd(key, value);
            }
        }

        return replaced;
    }
}
