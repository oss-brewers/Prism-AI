using System.Globalization;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Models;

/// <summary>Decorator 3 of the model chain (design 05, section 2; design 07, section 3; MEM-2, MEM-3). It sits beneath the step journal and
/// above the budget, so that the budget reserves for the request that will be sent. In this phase it passes the messages through and keeps the
/// context-window guard only, the strategy <c>None</c> of design 07: a request whose estimate does not fit the usable window of every model
/// it could be answered from (the window less the maximum output) is refused with <c>context.window_exceeded</c>, before any reservation and
/// any call. The strategies that shorten the history, and the check of what a strategy returned, join with WP-5.2.</summary>
internal sealed class ContextStrategyChatClient(IChatClient inner, RunModelContext context, StepModelClientFactory models) : DelegatingChatClient(inner)
{
    /// <summary>The client beneath: the budget.</summary>
    internal IChatClient Inner => InnerClient;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? [.. messages];
        await GuardAsync(list, options, cancellationToken);
        return await base.GetResponseAsync(list, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? [.. messages];
        await GuardAsync(list, options, cancellationToken);
        await foreach (var update in base.GetStreamingResponseAsync(list, options, cancellationToken))
        {
            yield return update;
        }
    }

    private async ValueTask GuardAsync(IList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var route = await models.ResolveAsync(context, ct);
        foreach (var model in route)
        {
            if (model.ContextWindow is not { } window)
            {
                continue;
            }

            var output = options?.MaxOutputTokens ?? model.MaxOutputTokens ?? 0;
            var usable = window - output;
            var estimate = models.Catalogue!.GetTokenCounter(model).Count(messages, options);
            if (estimate > usable)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ContextWindowExceeded,
                    string.Create(CultureInfo.InvariantCulture,
                        $"The request is estimated at {estimate} tokens, and the model {model.Reference} has {usable} of its window of {window} for it, after {output} for the output."),
                    metadata: new Dictionary<string, object?> { ["model"] = model.Reference.ToString(), ["estimate"] = estimate, ["usable"] = usable, ["window"] = window }));
            }
        }
    }
}
