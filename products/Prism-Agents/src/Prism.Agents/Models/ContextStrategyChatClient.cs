using System.Buffers;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Contexts;
using Prism.Agents.Sessions;

namespace Prism.Agents.Models;

/// <summary>Decorator 3 of the model chain (design 05, section 2; design 07, section 3; MEM-2, MEM-3, GWY-10). It sits beneath the step journal
/// and above the budget, so that the budget reserves for the request that will be sent, and a replayed step, which the journal answers, reaches
/// it not at all. Before each model call it estimates the request with the token counter of each model the step could be answered from
/// (<c>IModelCatalogue.GetTokenCounter</c>); when the estimate passes 80% of the usable window (the window less the maximum output) it applies the
/// agent's context strategy to the history, and to nothing else: the instructions travel in the options, and the context providers' blocks are
/// set aside and put back after it. What the strategy returned is checked (<see cref="ContextIntegrityChecker"/>); a result that breaks a call
/// from its result, or drops the latest user message, is discarded, the built-in window of whole turns is applied in its place, and
/// <c>context.strategy_rejected</c> is logged and counted. The window guard (<see cref="ContextWindowGuard"/>) then refuses a request that still
/// does not fit, before any reservation and any call. What the strategy did is recorded in the step's request manifest.</summary>
internal sealed class ContextStrategyChatClient(IChatClient inner, RunModelContext context, StepModelClientFactory models, ILogger? logger = null) : DelegatingChatClient(inner)
{
    /// <summary>The share of the usable window above which the strategy is applied.</summary>
    public const double Share = 0.8;

    /// <summary>The part of the step's request manifest that records what the strategy did.</summary>
    public const string ManifestPart = "history";

    private static readonly Meter Meter = new("Prism.Agents");
    private static readonly Counter<long> Rejections = Meter.CreateCounter<long>("prism.agents.context.strategy_rejected",
        description: "Results of a context strategy that broke the history and were replaced by the window of whole turns.");

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>The client beneath: the budget.</summary>
    internal IChatClient Inner => InnerClient;

    /// <summary>The strategy of the agent: its own, or <c>Automatic</c>.</summary>
    internal IChatReducer Strategy => context.Agent.Context.Strategy ?? ContextStrategies.Automatic();

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        options = WithoutConversation(options);
        var list = await PrepareAsync(messages as IList<ChatMessage> ?? [.. messages], options, cancellationToken);
        return await base.GetResponseAsync(list, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options = WithoutConversation(options);
        var list = await PrepareAsync(messages as IList<ChatMessage> ?? [.. messages], options, cancellationToken);
        await foreach (var update in base.GetStreamingResponseAsync(list, options, cancellationToken))
        {
            yield return update;
        }
    }

    private async ValueTask<IList<ChatMessage>> PrepareAsync(IList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var route = await models.ResolveAsync(context, ct);
        var windows = ContextWindowGuard.WindowsOf(models.Catalogue, route, options);
        if (windows.Count == 0)
        {
            return messages;
        }

        var threshold = (int)(windows.Min(w => w.Allowed) * Share);
        var strategy = Strategy;
        var result = messages;
        if (strategy is not NoneStrategy && ContextWindowGuard.Estimate(windows, messages, options) > threshold)
        {
            result = await ApplyAsync(strategy, messages, options, windows, threshold, ct);
        }

        ContextWindowGuard.Check(windows, result, options);
        return result;
    }

    private async ValueTask<IList<ChatMessage>> ApplyAsync(IChatReducer strategy, IList<ChatMessage> messages, ChatOptions? options, IReadOnlyList<ModelWindow> windows,
        int threshold, CancellationToken ct)
    {
        // The strategy sees the history only: the providers' blocks are set aside, and put back after it.
        var blocks = messages.Where(IsContext).ToList();
        var history = messages.Where(m => !IsContext(m)).ToList();
        var target = Math.Max(1, threshold - ContextWindowGuard.Estimate(windows, blocks, null));
        var reducer = strategy is IBoundContextStrategy bound
            ? bound.Bind(new ContextStrategyBinding(target, bound.SummaryModel is { } model ? Summarizer(model) : null))
            : strategy;
        List<ChatMessage> reduced = [.. await reducer.ReduceAsync(history, ct)];
        var violations = ContextIntegrityChecker.Check(history, reduced);
        var rejected = false;
        if (violations.Count > 0)
        {
            rejected = true;
            Rejections.Add(1);
            _logger.LogWarning("{Code}: the context strategy {Strategy} of the agent {Agent} broke the history in step {Step} of the run {Run} ({Violations}); the window of whole turns was applied in its place.",
                AgentErrorCodes.ContextStrategyRejected, ContextStrategies.Describe(strategy), context.Agent.Name, context.Step, context.Run, string.Join(" ", violations));
            reduced = [.. WholeTurnWindow.Reduce(history, h => ContextWindowGuard.Estimate(windows, [.. h, .. blocks], options) <= threshold)];
            var still = ContextIntegrityChecker.Check(history, reduced);
            if (still.Count > 0)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ContextIntegrityViolated,
                    $"The history of step {context.Step} cannot be made to fit without breaking it: {string.Join(" ", still)}"));
            }
        }

        Record(strategy, history, reduced, rejected, violations);
        return [.. reduced, .. blocks];
    }

    // The client that writes a strategy's summaries: the gateway's client for the model named for it, beneath the run's budget, with the feature
    // agents.summary (design 05, section 2; design 07, section 3).
    private BudgetChatClient Summarizer(Prism.Gateway.ModelTarget model)
    {
        var summary = new RunModelContext(context.Tenant, context.Run, context.Session, context.User, context.Agent with { Model = model, FallbackModels = [] },
            context.Budget, context.Time, context.Parameters, RunModelContext.SummaryFeature);
        summary.BeginStep(Math.Max(0, context.Step), context.Deadline is { } deadline ? deadline - context.Now() : TimeSpan.FromMinutes(5));
        return new BudgetChatClient(summary, models, (InnerClient as BudgetChatClient)?.Files, (InnerClient as BudgetChatClient)?.Logger);
    }

    // What the strategy did, for the step's request manifest: the sequences it kept, how many messages it removed, and the text of anything it
    // wrote, such as a summary, which cannot be read again from the stores.
    private void Record(IChatReducer strategy, List<ChatMessage> history, List<ChatMessage> reduced, bool rejected, IReadOnlyList<ContextViolation> violations)
    {
        var kept = reduced.Select(StoredChatHistoryProvider.SeqOf).Where(s => s is not null).Select(s => s!.Value).ToList();
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("strategy", ContextStrategies.Describe(strategy));
            w.WriteNumber("messages", history.Count);
            w.WriteNumber("kept", reduced.Count);
            w.WriteNumber("removed", Math.Max(0, history.Count - reduced.Count(m => history.Contains(m))));
            if (kept.Count > 0)
            {
                w.WriteNumber("from_seq", kept.Min());
                w.WriteNumber("to_seq", kept.Max());
            }

            w.WriteStartArray("written");
            foreach (var message in reduced.Where(m => !history.Contains(m)))
            {
                w.WriteStringValue(message.Text);
            }

            w.WriteEndArray();

            // Where each message of the result came from, so that the step can be reconstructed exactly (design 11, section 6; WP-8.3): the
            // ranges of the history's indexes it kept, in order, and the place and role of each message it wrote.
            WritePlaces(w, history, reduced);
            if (rejected)
            {
                w.WriteBoolean("rejected", true);
                w.WriteStartArray("violations");
                foreach (var violation in violations)
                {
                    w.WriteStringValue(violation.Detail);
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        context.ManifestParts[ManifestPart] = JsonElement.Parse(buffer.WrittenSpan);
    }

    private static void WritePlaces(Utf8JsonWriter w, List<ChatMessage> history, List<ChatMessage> reduced)
    {
        var index = new Dictionary<ChatMessage, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < history.Count; i++)
        {
            index.TryAdd(history[i], i);
        }

        w.WriteStartArray("kept_ranges");
        int? start = null, end = null;
        foreach (var message in reduced)
        {
            if (!index.TryGetValue(message, out var at))
            {
                continue;
            }

            if (start is not null && at == end + 1)
            {
                end = at;
                continue;
            }

            Range(w, start, end);
            (start, end) = (at, at);
        }

        Range(w, start, end);
        w.WriteEndArray();
        w.WriteStartArray("written_detail");
        for (var i = 0; i < reduced.Count; i++)
        {
            if (!index.ContainsKey(reduced[i]))
            {
                w.WriteStartObject();
                w.WriteNumber("at", i);
                w.WriteString("role", reduced[i].Role.Value);
                w.WriteEndObject();
            }
        }

        w.WriteEndArray();
    }

    private static void Range(Utf8JsonWriter w, int? start, int? end)
    {
        if (start is { } from && end is { } to)
        {
            w.WriteStartArray();
            w.WriteNumberValue(from);
            w.WriteNumberValue(to);
            w.WriteEndArray();
        }
    }

    // History is never kept in a provider's own conversation storage (design 07, section 2): a conversation identifier that a response carried,
    // and that the function-invoking client copied onto the options, is not sent, so every request carries the whole history from the session.
    private static ChatOptions? WithoutConversation(ChatOptions? options)
    {
        if (options?.ConversationId is null)
        {
            return options;
        }

        var copy = options.Clone();
        copy.ConversationId = null;
        return copy;
    }

    private static bool IsContext(ChatMessage message) => message.GetAgentRequestMessageSourceType() == AgentRequestMessageSourceType.AIContextProvider;
}
